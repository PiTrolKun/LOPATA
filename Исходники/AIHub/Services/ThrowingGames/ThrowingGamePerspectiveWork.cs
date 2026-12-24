using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGamePerspectiveResult(string ProjectId, string SourcePath, ThrowingGameTilt Tilt, string Path,
    string? OperationId = null);

internal sealed class ThrowingGamePerspectiveWork(VisualComponents components)
{
    internal string ImageModelId { get; set; } = VisualComponents.Turbo;
    internal const string BackgroundKind = "throwing_games.perspective";
    private const string Family = "ThrowingGames/Perspective";
    private const string Scenario = "throwing-games/perspective";
    private const string ResultName = "perspective.png";
    internal const int DirectionalRecipe = 2;
    internal const int FullFrameRecipe = 3;

    private sealed record Job(string Id, string ProjectId, string SourcePath, string SourceHash,
        ThrowingGameTilt Tilt, string EngineSetId, int Seed, DateTimeOffset SubmittedAt, ThrowingGamePerspective? View = null,
        int RecipeVersion = 0)
    {
        public string ImageModelId { get; init; } = VisualComponents.Turbo;
    }
    private sealed record Checkpoint(string Components);

    internal Task<bool> PrepareAsync(bool download, CancellationToken token) =>
        new ThrowingGameExpansion(components) { ImageModelId = ImageModelId }.PrepareAsync(download, token);

    internal async Task<ThrowingGamePerspectiveResult> GenerateAsync(string projectId, string sourcePath,
        ThrowingGameTilt tilt, IProgress<BitmapSource>? preview, CancellationToken token, ThrowingGamePerspective? view = null)
    {
        Validate(projectId, tilt);
        sourcePath = Path.GetFullPath(sourcePath);
        var hash = await ThrowingGameExpansion.HashAsync(sourcePath, token);
        var recipe = view == ThrowingGamePerspective.Top && tilt.RequiresAi ? FullFrameRecipe : view.HasValue ? DirectionalRecipe : 0;
        var job = new Job(Guid.NewGuid().ToString("N"), projectId, sourcePath, hash, tilt,
            EngineSetSelection.ActiveId, RandomNumberGenerator.GetInt32(int.MaxValue), DateTimeOffset.UtcNow, view,
            recipe) { ImageModelId = ImageModelId };
        var state = new BackgroundOperationState
        {
            Id = job.Id, Project = projectId, Kind = BackgroundKind, Title = "Перспектива игрового мира",
            Input = JsonSerializer.SerializeToElement(job)
        };
        return await RunAsync(job, state, preview, token);
    }

    internal async Task RestoreAsync(BackgroundOperationState state, CancellationToken token) =>
        await RunAsync(ReadJob(state), state, null, token);

    internal static ThrowingGamePerspectiveResult? TryGetResult(BackgroundOperationState state)
    {
        if (state.Kind != BackgroundKind || state.Phase != BackgroundOperationPhase.Completed) return null;
        try
        {
            var job = ReadJob(state);
            var path = Path.Combine(Workspace(job.Id), ResultName);
            SafeUpdatePath.RejectLinks(path);
            return File.Exists(path) ? new(job.ProjectId, job.SourcePath, job.Tilt, path, job.Id) : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private Task<ThrowingGamePerspectiveResult> RunAsync(Job job, BackgroundOperationState state,
        IProgress<BitmapSource>? preview, CancellationToken token)
    {
        var checkpoint = state.Checkpoint?.Deserialize<Checkpoint>();
        return ApplicationBackgroundOperations.RunAsync(BackgroundKind, state.Title, job.ProjectId, job,
            attempt => ExecuteAsync(job, checkpoint, next =>
            {
                checkpoint = next;
                ApplicationBackgroundOperations.Current?.SaveCheckpoint(next);
            }, preview, attempt), token, state);
    }

    private async Task<ThrowingGamePerspectiveResult> ExecuteAsync(Job job, Checkpoint? checkpoint,
        Action<Checkpoint> saveCheckpoint, IProgress<BitmapSource>? preview, CancellationToken token)
    {
        if (job.EngineSetId != EngineSetSelection.ActiveId)
            throw new BackgroundOperationWaitingException("Generation.Qwen.EngineSetRequired");
        var source = await ThrowingGameExpansion.ReadVerifiedAsync(job.SourcePath, job.SourceHash, token);
        if (!ProfessionalImageCanvas.SupportedSize(source.PixelWidth, source.PixelHeight))
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        var model = ThrowingGameProjects.ImageModel(job.ImageModelId);
        var cards = await components.PrepareArtistAsync(model.Id, images: true, download: false, null, token)
            ?? throw new BackgroundOperationWaitingException("Generation.DownloadRequired");
        var identity = ThrowingGameExpansion.ComponentIdentity(cards);
        if (checkpoint is not null && checkpoint.Components != identity)
            throw new BackgroundOperationFailedException("ProfessionalImages.ResumeComponentsChanged");
        saveCheckpoint(new(identity));

        var folder = Workspace(job.Id);
        var runtimeFolder = Path.Combine(folder, "runtime");
        SafeUpdatePath.RejectLinks(runtimeFolder);
        ImageGenerationSessionStore.EnsureInitialized(runtimeFolder, job.Id);
        var reference = job.SourcePath;
        if (Path.GetExtension(reference).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))
        {
            reference = Path.Combine(runtimeFolder, "original.png");
            await Task.Run(() => ThrowingGameExpansion.WritePng(reference, source, null, token), token);
        }
        var (width, height) = ProfessionalImageExecutor.Fit(model.Id, source.PixelWidth, source.PixelHeight);
        ImageGenerationInitialization? initialization = null;
        if (job.RecipeVersion is DirectionalRecipe or FullFrameRecipe && job.View == ThrowingGamePerspective.Top)
        {
            var guide = Path.Combine(runtimeFolder, "camera-guide.png");
            await Task.Run(() =>
            {
                var scaled = new TransformedBitmap(source, new ScaleTransform(width / (double)source.PixelWidth,
                    height / (double)source.PixelHeight));
                var projection = ThrowingGamePerspectiveRaster.RenderGuide(scaled, job.Tilt, token);
                ThrowingGameExpansion.WritePng(guide, projection, null, token);
            }, token);
            // Turbo uses six denoising steps at .82, keeping the projection while giving it more room to rebuild the scene.
            initialization = new(guide, job.RecipeVersion == FullFrameRecipe ? .82 : .7);
        }
        var revision = VisualComponents.ArtistRevision(model.Id, cards);
        var references = new[] { reference };
        var prompt = Prompt(job.Tilt, job.View, job.RecipeVersion);
        if (IdeogramSession.Supports(model.Id) && initialization is not null)
        {
            references = [initialization.ImagePath, reference];
            initialization = null;
            prompt = "Use image 1 for camera geometry and image 2 for the original scene details. " + prompt;
        }
        var request = new ImageGenerationRequest(job.Id, model.Id, prompt, width, height,
            [job.Seed], components.Root, runtimeFolder)
        {
            EngineSetId = job.EngineSetId, SubmittedAt = job.SubmittedAt, ReferenceImages = references,
            Initialization = initialization,
            Metadata = new(ImageGenerationMetadata.Author(null), Scenario + "/ai") { ArtistRevision = revision }
        };
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(null);
        var runtime = new ImageGenerationRuntime(preview is null ? null : new ImageGenerationNativeWorker(preview));
        var turn = await runtime.RunAsync(request, cards, null, token, recordBackgroundCheckpoint: false);
        var result = turn.Results.Single();
        if (result.ProcessingError is { } error) throw new BackgroundOperationFailedException(error);
        var receipt = result.Runtime ?? throw new BackgroundOperationFailedException("Generation.InvalidImage");
        var generated = ImageGenerationSessionStore.ResultPath(request, result.Index);
        var destination = Path.Combine(folder, ResultName);
        await Task.Run(() =>
        {
            var fields = ImageGenerationMetadata.ForOutput(PngTextMetadata.Read(generated), request,
                source.PixelWidth, source.PixelHeight, ImageRasterScaler.Algorithm(width, height, source.PixelWidth, source.PixelHeight))
                .ToDictionary();
            var provenance = new OutputProvenance
            {
                Scenario = Scenario + "/ai", CreatedUtc = job.SubmittedAt,
                Models = [new(model.Id, model.Name, receipt.ArtistRevision ?? revision ?? "", "perspective edit")],
                ModelHistory = "recorded-perspective"
            };
            fields["LOPATA.Provenance"] = provenance.Json();
            ImageRasterScaler.SavePng(generated, destination, source.PixelWidth, source.PixelHeight, fields, token);
        }, token);
        return new(job.ProjectId, job.SourcePath, job.Tilt, destination, job.Id);
    }

    internal static string Prompt(ThrowingGameTilt tilt, ThrowingGamePerspective? view = null, int recipeVersion = 0)
    {
        var horizontal = tilt.Horizontal < 0 ? "left" : "right";
        var vertical = tilt.Vertical < 0 ? "top" : "bottom";
        var direction = Math.Abs(tilt.Horizontal) < 0.05 ? vertical : Math.Abs(tilt.Vertical) < 0.05
            ? horizontal : vertical + "-" + horizontal;
        var parts = direction == horizontal || direction == vertical ? "" : FormattableString.Invariant(
            $" Horizontal component: {Math.Abs(tilt.Horizontal):0.0} degrees toward {horizontal}. Vertical component: {Math.Abs(tilt.Vertical):0.0} degrees toward {vertical}.");
        if (recipeVersion == FullFrameRecipe && view == ThrowingGamePerspective.Top)
        {
            var edge = CameraEdge(tilt, direction, horizontal, vertical);
            return FormattableString.Invariant($"Render a continuous full-frame image of the scene in reference image 1, photographed from a new low oblique camera position. Move the camera toward the {edge} and lower it {tilt.Degrees:0.0} degrees from vertical. Look inward at {90 - tilt.Degrees:0.0} degrees above the ground. Show the horizontal plane receding into the distance and rebuild the nearest facing sides, foreground and distant background with plausible depth. Preserve the original scene, layout, orientation, poses, gaze and lighting. Carry the surrounding scene and its textures continuously to the four edges, including above, below and on both sides of the main subject.{parts}");
        }
        if (recipeVersion == DirectionalRecipe && view is { } sourceView)
        {
            const string preserve = " Preserve the contents, placement and orientation of objects, and the pose and gaze of any subjects from reference image 1. Reconstruct the surfaces and surroundings revealed by the new camera position with the original materials, colors and lighting. Compose one continuous full-frame scene with all main subjects in view.";
            var camera = sourceView == ThrowingGamePerspective.Top
                ? FormattableString.Invariant($"Change only the camera position. Lower the camera from the overhead view in reference image 1 toward a side view by {tilt.Degrees:0.0} degrees. Set the camera at {90 - tilt.Degrees:0.0} degrees above the ground, facing inward from the {direction} edge.{parts} Use the ground-plane perspective of the initial canvas and continue the natural scenery into the blank space around the transformed image.")
                : FormattableString.Invariant($"Change only the camera position. Raise the camera from the side view in reference image 1 to an oblique three-quarter view at {tilt.Degrees:0.0} degrees above the ground. Place it toward the {direction} edge facing inward, so the upper and near-facing surfaces are visible.{parts}");
            return camera + preserve;
        }
        if (view == ThrowingGamePerspective.Top)
            return FormattableString.Invariant(
                $"Create a new oblique bird's-eye camera view of the same scene from the overhead reference in image 1. Lower the camera by {tilt.Degrees:0.0} degrees from the overhead direction toward the {direction} edge, which is closer to the viewer.{parts} Make the camera change visible: foreshorten the ground plane toward the far edge and show the newly visible near-facing sides of raised objects. Keep the same subjects, their layout and the visual style. Reframe to keep the main scene inside the image. Fill the whole frame. No added borders, labels or interface.");
        return FormattableString.Invariant(
            $"Re-render the same game scenery in image 1 with a {tilt.Degrees:0.0} degree camera tilt, bringing the {direction} edge of the scene closer to the viewer.{parts} Preserve the scene, objects, their relative placement, style, lighting and framing. Reconstruct only surfaces newly visible at this angle. Fill the whole frame. No added borders, labels or interface.");
    }

    private static string CameraEdge(ThrowingGameTilt tilt, string direction, string horizontal, string vertical)
    {
        if (direction == horizontal || direction == vertical) return direction + " edge";
        var x = Math.Abs(tilt.Horizontal);
        var y = Math.Abs(tilt.Vertical);
        if (x < y / 4) return $"{vertical} edge, slightly to the {horizontal},";
        if (y < x / 4) return $"{horizontal} edge, slightly toward the {vertical},";
        return direction + " edge";
    }

    internal static void WriteManual(string source, string destination, ThrowingGameTilt tilt, ThrowingGameHorizon? horizon,
        CancellationToken token)
    {
        if (tilt.RequiresAi) throw new InvalidOperationException("ThrowingGames.Perspective.AiRequired");
        var image = ThrowingGamePerspectiveRaster.ReadImage(source);
        var rendered = ThrowingGamePerspectiveRaster.Render(image, tilt, token, horizon);
        ThrowingGameExpansion.WritePng(destination, rendered,
            new OutputProvenance { Scenario = Scenario + "/manual", CreatedUtc = DateTimeOffset.UtcNow }, token);
    }

    private static Job ReadJob(BackgroundOperationState state)
    {
        var job = state.Input.Deserialize<Job>();
        if (state.Kind != BackgroundKind || job is null || !Guid.TryParseExact(job.Id, "N", out _)
            || job.Id != state.Id || job.ProjectId != state.Project || !Path.IsPathFullyQualified(job.SourcePath)
            || job.View is not (null or ThrowingGamePerspective.Side or ThrowingGamePerspective.Top)
            || !(job.RecipeVersion == 0 || job.RecipeVersion == DirectionalRecipe && job.View.HasValue
                || job.RecipeVersion == FullFrameRecipe && job.View == ThrowingGamePerspective.Top && job.Tilt.RequiresAi))
            throw new InvalidDataException("Generation.InvalidInput");
        Validate(job.ProjectId, job.Tilt);
        return job;
    }

    private static void Validate(string projectId, ThrowingGameTilt tilt)
    {
        if (!Guid.TryParseExact(projectId, "N", out _) || !tilt.IsValid || tilt.Degrees < 0.05)
            throw new ArgumentException("Generation.InvalidInput");
    }

    private static string Workspace(string id) => ManagedWorkStorage.Current.Job(Family, id, temporary: true);
}
