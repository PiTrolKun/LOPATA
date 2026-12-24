using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameSideRepairWork(VisualComponents components)
{
    internal string ImageModelId { get; set; } = VisualComponents.Turbo;
    internal const string BackgroundKind = "throwing_games.side_layer_repair";
    private const string Scenario = "throwing-games/side-layer-repair";

    private sealed record Job(string Id, string ProjectId, string Fingerprint, ThrowingGameSideRepairLayer Layer,
        string EngineSetId, int Seed, DateTimeOffset Created, int Width, int Height, string ReferenceHash, string MaskHash)
    {
        public string ImageModelId { get; init; } = VisualComponents.Turbo;
    }

    internal async Task<ThrowingGameSideRepairResult?> GenerateAsync(ThrowingGameCollisionScene scene, BitmapSource frame,
        ThrowingGameSideSceneAssembly assembly, ThrowingGameSideRepairLayer layer, string title, CancellationToken token)
    {
        var id = Guid.NewGuid().ToString("N");
        var engineSet = EngineSetSelection.ActiveId;
        var job = await Task.Run(() =>
        {
            var input = ThrowingGameSideRepair.Prepare(frame, assembly, layer, token);
            if (!input.Mask.Contains((byte)1)) return null;
            var (referenceHash, maskHash) = WriteInputFiles(Workspace(id), input.Reference, input.Mask, token);
            return new Job(id, scene.ProjectId, ThrowingGameSideRepair.Fingerprint(scene, assembly), layer, engineSet,
                RandomNumberGenerator.GetInt32(int.MaxValue), DateTimeOffset.UtcNow, input.Reference.PixelWidth,
                input.Reference.PixelHeight, referenceHash, maskHash) { ImageModelId = ImageModelId };
        }, token);
        if (job is null) return null;
        return await RunAsync(job, new BackgroundOperationState
        {
            Id = id, Kind = BackgroundKind, Project = job.ProjectId, Title = title,
            Input = JsonSerializer.SerializeToElement(job)
        }, token);
    }

    internal static (string ReferenceHash, string MaskHash) WriteInputFiles(string workspace, BitmapSource reference,
        byte[] mask, CancellationToken token)
    {
        var imagePath = FileAt(workspace, "reference.png");
        var maskPath = FileAt(workspace, "holes.mask");
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(workspace);
        ThrowingGameExpansion.WritePng(imagePath, reference, null, token);
        File.WriteAllBytes(maskPath, mask);
        return (HashFile(imagePath), Convert.ToHexString(SHA256.HashData(mask)));
    }

    internal async Task RestoreAsync(BackgroundOperationState state, CancellationToken token) =>
        await RunAsync(ReadJob(state), state, token);

    internal static ThrowingGameSideRepairResult? TryGetResult(BackgroundOperationState? state, string projectId)
    {
        if (state is not { Phase: BackgroundOperationPhase.Completed, Kind: BackgroundKind } || state.Project != projectId)
            return null;
        try
        {
            var result = Result(ReadJob(state));
            return File.Exists(result.Path) && !File.Exists(HandledPath(result)) ? result : null;
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal static void MarkHandled(ThrowingGameSideRepairResult result)
    {
        File.WriteAllText(HandledPath(result), "");
        ApplicationBackgroundOperations.Current?.Acknowledge(result.Id);
    }

    private Task<ThrowingGameSideRepairResult> RunAsync(Job job, BackgroundOperationState state, CancellationToken token)
    {
        var checkpoint = state.Checkpoint is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;
        return ApplicationBackgroundOperations.RunAsync(BackgroundKind, state.Title, job.ProjectId, job,
            attempt => ExecuteAsync(job, checkpoint, identity =>
            {
                checkpoint = identity;
                ApplicationBackgroundOperations.Current?.SaveCheckpoint(identity);
            }, attempt), token, state);
    }

    private async Task<ThrowingGameSideRepairResult> ExecuteAsync(Job job, string? checkpoint, Action<string> save, CancellationToken token)
    {
        var result = Result(job);
        if (File.Exists(result.Path)) return result;
        var model = ThrowingGameProjects.ImageModel(job.ImageModelId);
        if (job.EngineSetId != EngineSetSelection.ActiveId || !ImageGenerationCatalog.SupportsEngineSet(model, job.EngineSetId))
            throw new BackgroundOperationWaitingException("Generation.Qwen.EngineSetRequired");
        var workspace = Workspace(job.Id);
        var reference = FileAt(workspace, "reference.png");
        var mask = await File.ReadAllBytesAsync(FileAt(workspace, "holes.mask"), token);
        if (mask.Length != job.Width * job.Height || HashFile(reference) != job.ReferenceHash
            || Convert.ToHexString(SHA256.HashData(mask)) != job.MaskHash)
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        var cards = await components.PrepareArtistAsync(model.Id, images: true, download: false, null, token)
            ?? throw new BackgroundOperationWaitingException("Generation.DownloadRequired");
        var identity = ThrowingGameExpansion.ComponentIdentity(cards);
        if (checkpoint is not null && checkpoint != identity)
            throw new BackgroundOperationFailedException("ProfessionalImages.ResumeComponentsChanged");
        save(identity);
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(null);

        var (width, height) = ProfessionalImageExecutor.Fit(model.Id, job.Width, job.Height);
        var session = FileAt(workspace, "runtime");
        ImageGenerationSessionStore.EnsureInitialized(session, job.Id);
        var plan = job.Layer == ThrowingGameSideRepairLayer.Middle ? "middle scene layer" : "far background layer";
        var prompt = $"Inpaint only the bright magenta cutouts of this {plan} for a side-view video-game scene. "
            + "Continue existing nearby shapes, colors, illumination, textures and perspective naturally into the marked gaps. "
            + "Gray areas belong to other layers and stay untouched. Keep composition and framing. No new people, text, frame or watermark.";
        var request = new ImageGenerationRequest(job.Id, model.Id, prompt, width, height, [job.Seed], components.Root, session)
        {
            EngineSetId = job.EngineSetId, SubmittedAt = job.Created, ReferenceImages = [reference]
        };
        var turn = await new ImageGenerationRuntime().RunAsync(request, cards, null, token, recordBackgroundCheckpoint: false);
        var generated = turn.Results.Single();
        if (generated.ProcessingError is { } problem) throw new BackgroundOperationFailedException(problem);
        var runtime = generated.Runtime ?? throw new BackgroundOperationFailedException("Generation.InvalidImage");
        var revision = VisualComponents.ArtistRevision(model.Id, cards);
        var facts = new OutputProvenance
        {
            Scenario = Scenario, CreatedUtc = job.Created,
            Models = [new(model.Id, model.Name, runtime.ArtistRevision ?? revision ?? "", "side-layer repair")]
        };
        await Task.Run(() =>
        {
            var input = ThrowingGamePerspectiveRaster.ReadImage(ImageGenerationSessionStore.ResultPath(request, generated.Index), 2048);
            var patch = ThrowingGameSideRepair.Extract(input, mask, job.Width, job.Height, token)
                ?? throw new BackgroundOperationFailedException("ThrowingGames.SideAssembly.RepairIncomplete");
            ThrowingGameExpansion.WritePng(result.Path, patch, facts, token);
        }, token);
        return result;
    }

    private static Job ReadJob(BackgroundOperationState state)
    {
        var job = state.Input.Deserialize<Job>() ?? throw new InvalidDataException("Generation.InvalidInput");
        if (!Guid.TryParseExact(job.Id, "N", out _) || !Guid.TryParseExact(job.ProjectId, "N", out _)
            || state.Id != job.Id || state.Project != job.ProjectId || state.Kind != BackgroundKind
            || !Enum.IsDefined(job.Layer) || job.Fingerprint is not { Length: 64 } || !job.Fingerprint.All(Uri.IsHexDigit)
            || job.Width is < 1 or > 1280 || job.Height is < 1 or > 1280)
            throw new InvalidDataException("Generation.InvalidInput");
        return job;
    }

    private static ThrowingGameSideRepairResult Result(Job job) =>
        new(job.Id, job.Fingerprint, job.Layer, FileAt(Workspace(job.Id), "repair.png"));

    private static string Workspace(string id) => ManagedWorkStorage.Current.Job("ThrowingGames/SideLayerRepairs", id, temporary: true);

    private static string HandledPath(ThrowingGameSideRepairResult result) => FileAt(Workspace(result.Id), "handled");

    private static string FileAt(string workspace, string name)
    {
        var path = Path.Combine(workspace, name);
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    private static string HashFile(string path)
    {
        using var input = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(input));
    }
}
