using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.VisualScenario;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameRoundTargetImageWork(VisualComponents components, bool partTexture = false)
{
    internal string ImageModelId { get; set; } = VisualComponents.Turbo;
    internal const string BackgroundKind = "throwing_games.round_target_image";
    internal const string PartTextureKind = "throwing_games.part_texture";
    internal const int MaximumPrompt = 500;
    private const int Size = 512;

    private sealed record ImageRecipe(string Kind, string WorkspaceFamily, string ResultFile,
        string Scenario, string ModelRole, string PromptPrefix);

    private static readonly ImageRecipe RoundTarget = new(BackgroundKind, "ThrowingGames/RoundTargetImages", "face.png",
        "throwing-games/round-target/face", "target face",
        "Square flat artwork for the printed front face of a round game target. "
        + "Keep the subject and key details inside the inscribed circle, with decorative artwork continuing to every edge. "
        + "A straight-on flat print with no perspective, lighting, room or product mockup. ");

    private static readonly ImageRecipe PartTexture = new(PartTextureKind, "ThrowingGames/PartTextures", "texture.png",
        "throwing-games/parts/texture", "part texture",
        "Square flat artwork for a 3D game object's surface texture. "
        + "Show the requested material or design straight-on and edge-to-edge, with seamless edges for repeating patterns. "
        + "No rendered object, framing, perspective or cast shadows. ");

    private readonly ImageRecipe _recipe = partTexture ? PartTexture : RoundTarget;

    private sealed record Job(string Id, string ProjectId, string Style, string EngineSetId, int Seed, DateTimeOffset SubmittedAt)
    {
        public string ImageModelId { get; init; } = VisualComponents.Turbo;
    }

    internal Task<string> GenerateAsync(string projectId, string style, string title, CancellationToken token)
    {
        var job = new Job(Guid.NewGuid().ToString("N"), projectId, style.Trim(), EngineSetSelection.ActiveId,
            RandomNumberGenerator.GetInt32(int.MaxValue), DateTimeOffset.UtcNow) { ImageModelId = ImageModelId };
        Validate(job);
        return RunAsync(job, new BackgroundOperationState
        {
            Id = job.Id, Kind = _recipe.Kind, Project = projectId, Title = title, Input = JsonSerializer.SerializeToElement(job)
        }, token);
    }

    internal async Task RestoreAsync(BackgroundOperationState state, CancellationToken token) =>
        await RunAsync(ReadJob(state, _recipe), state, token);

    internal static string? TryGetResult(BackgroundOperationState? state, string projectId) =>
        TryGetResult(state, projectId, RoundTarget);

    internal static string? TryGetPartTextureResult(BackgroundOperationState? state, string projectId) =>
        TryGetResult(state, projectId, PartTexture);

    private static string? TryGetResult(BackgroundOperationState? state, string projectId, ImageRecipe recipe)
    {
        if (state is not { Phase: BackgroundOperationPhase.Completed } || state.Kind != recipe.Kind || state.Project != projectId)
            return null;
        try
        {
            var file = ResultPath(ReadJob(state, recipe).Id, recipe);
            return File.Exists(file) && !File.Exists(HandledPath(file)) ? file : null;
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal static void MarkHandled(string path) => MarkHandled(path, RoundTarget);

    internal static void MarkPartTextureHandled(string path) => MarkHandled(path, PartTexture);

    private static void MarkHandled(string path, ImageRecipe recipe)
    {
        var id = Path.GetFileName(Path.GetDirectoryName(path));
        if (!Guid.TryParseExact(id, "N", out _) || !string.Equals(path, ResultPath(id!, recipe), StringComparison.OrdinalIgnoreCase))
            return;
        File.WriteAllText(HandledPath(path), "");
        ApplicationBackgroundOperations.Current?.Acknowledge(id!);
    }

    private Task<string> RunAsync(Job job, BackgroundOperationState state, CancellationToken token)
    {
        var checkpoint = state.Checkpoint is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;
        return ApplicationBackgroundOperations.RunAsync(_recipe.Kind, state.Title, job.ProjectId, job,
            attempt => ExecuteAsync(job, checkpoint, identity =>
            {
                checkpoint = identity;
                ApplicationBackgroundOperations.Current?.SaveCheckpoint(identity);
            }, attempt), token, state);
    }

    private async Task<string> ExecuteAsync(Job job, string? checkpoint, Action<string> saveCheckpoint, CancellationToken token)
    {
        var model = ThrowingGameProjects.ImageModel(job.ImageModelId);
        if (job.EngineSetId != EngineSetSelection.ActiveId || !ImageGenerationCatalog.SupportsEngineSet(model, job.EngineSetId))
            throw new BackgroundOperationWaitingException("Generation.Qwen.EngineSetRequired");
        var cards = await components.PrepareArtistAsync(model.Id, images: false, download: false, null, token)
            ?? throw new BackgroundOperationWaitingException("Generation.DownloadRequired");
        var identity = ThrowingGameExpansion.ComponentIdentity(cards);
        if (checkpoint is not null && checkpoint != identity)
            throw new BackgroundOperationFailedException("ProfessionalImages.ResumeComponentsChanged");
        saveCheckpoint(identity);
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(null);

        var session = Path.Combine(Workspace(job.Id, _recipe), "runtime");
        SafeUpdatePath.RejectLinks(session);
        ImageGenerationSessionStore.EnsureInitialized(session, job.Id);
        var revision = VisualComponents.ArtistRevision(model.Id, cards);
        var prompt = _recipe.PromptPrefix + job.Style;
        var request = new ImageGenerationRequest(job.Id, model.Id, prompt, Size, Size, [job.Seed], components.Root, session)
        {
            EngineSetId = job.EngineSetId, SubmittedAt = job.SubmittedAt,
            Metadata = new(ImageGenerationMetadata.Author(null), _recipe.Scenario) { ArtistRevision = revision }
        };
        var turn = await new ImageGenerationRuntime().RunAsync(request, cards, null, token, recordBackgroundCheckpoint: false);
        var result = turn.Results.Single();
        if (result.ProcessingError is { } problem) throw new BackgroundOperationFailedException(problem);
        var receipt = result.Runtime ?? throw new BackgroundOperationFailedException("Generation.InvalidImage");
        var input = ImageGenerationSessionStore.ResultPath(request, result.Index);
        var output = ResultPath(job.Id, _recipe);
        var fields = ImageGenerationMetadata.ForOutput(PngTextMetadata.Read(input), request,
            Size, Size, ImageRasterScaler.Algorithm(Size, Size, Size, Size)).ToDictionary();
        fields["LOPATA.Provenance"] = new OutputProvenance
        {
            Scenario = _recipe.Scenario, CreatedUtc = job.SubmittedAt,
            Models = [new(model.Id, model.Name, receipt.ArtistRevision ?? revision ?? "", _recipe.ModelRole)]
        }.Json();
        await Task.Run(() => ImageRasterScaler.SavePng(input, output, Size, Size, fields, token), token);
        return output;
    }

    private static Job ReadJob(BackgroundOperationState state, ImageRecipe recipe)
    {
        var job = state.Input.Deserialize<Job>() ?? throw new InvalidDataException("Generation.InvalidInput");
        Validate(job);
        if (state.Kind != recipe.Kind || job.Id != state.Id || job.ProjectId != state.Project)
            throw new InvalidDataException("Generation.InvalidInput");
        return job;
    }

    private static void Validate(Job job)
    {
        if (!Guid.TryParseExact(job.Id, "N", out _) || !Guid.TryParseExact(job.ProjectId, "N", out _)
            || job.Style is null or { Length: > MaximumPrompt })
            throw new InvalidDataException("Generation.InvalidInput");
    }

    private static string Workspace(string id, ImageRecipe recipe) =>
        ManagedWorkStorage.Current.Job(recipe.WorkspaceFamily, id, temporary: true);

    private static string ResultPath(string id, ImageRecipe recipe)
    {
        var path = Path.Combine(Workspace(id, recipe), recipe.ResultFile);
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    private static string HandledPath(string image)
    {
        var path = Path.Combine(Path.GetDirectoryName(image)!, "handled");
        SafeUpdatePath.RejectLinks(path);
        return path;
    }
}
