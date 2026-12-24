using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.VisualScenario;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameProjectileTextureWork(VisualComponents components)
{
    internal string ImageModelId { get; set; } = VisualComponents.Turbo;
    internal const string BackgroundKind = "throwing_games.projectile_texture";
    private const string Scenario = "throwing-games/projectile/texture";
    private const int Size = 512;
    internal const int MaximumStyle = 500;

    private sealed record Job(string Id, string ProjectId, string Style, string EngineSetId, string WoodId,
        int MetalSeed, int WoodSeed, DateTimeOffset SubmittedAt, int Atlas = 0)
    {
        public string ImageModelId { get; init; } = VisualComponents.Turbo;
    }

    internal Task<ThrowingGameProjectileTextures> GenerateAsync(string projectId, string style, string title,
        CancellationToken token)
    {
        var job = new Job(Guid.NewGuid().ToString("N"), projectId, style.Trim(), EngineSetSelection.ActiveId,
            Guid.NewGuid().ToString("N"), RandomNumberGenerator.GetInt32(int.MaxValue),
            RandomNumberGenerator.GetInt32(int.MaxValue), DateTimeOffset.UtcNow, ThrowingGameProjectileAtlas.Version) { ImageModelId = ImageModelId };
        Validate(job);
        var state = new BackgroundOperationState
        {
            Id = job.Id, Kind = BackgroundKind, Project = projectId, Title = title, Input = JsonSerializer.SerializeToElement(job)
        };
        return RunAsync(job, state, token);
    }

    internal async Task RestoreAsync(BackgroundOperationState state, CancellationToken token) =>
        await RunAsync(ReadJob(state), state, token);

    internal static ThrowingGameProjectileTextures? TryGetResult(BackgroundOperationState? state, string projectId)
    {
        if (state is not { Kind: BackgroundKind, Phase: BackgroundOperationPhase.Completed } || state.Project != projectId)
            return null;
        try
        {
            var job = ReadJob(state);
            var files = ResultPaths(job.Id, job.Atlas);
            return !File.Exists(HandledPath(files)) && File.Exists(files.Metal) && File.Exists(files.Wood) ? files : null;
        }
        catch (Exception error) when (error is JsonException or IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static void MarkHandled(ThrowingGameProjectileTextures files)
    {
        var id = Path.GetFileName(Path.GetDirectoryName(files.Metal));
        if (!Guid.TryParseExact(id, "N", out _) || files != ResultPaths(id!, files.Atlas)) return;
        var receipt = HandledPath(files);
        File.WriteAllText(receipt, string.Empty);
        ApplicationBackgroundOperations.Current?.Acknowledge(id!);
    }

    private static string HandledPath(ThrowingGameProjectileTextures files)
    {
        var receipt = Path.Combine(Path.GetDirectoryName(files.Metal)!, "handled");
        SafeUpdatePath.RejectLinks(receipt);
        return receipt;
    }

    private Task<ThrowingGameProjectileTextures> RunAsync(Job job, BackgroundOperationState state, CancellationToken token)
    {
        var checkpoint = state.Checkpoint is { ValueKind: JsonValueKind.String } element ? element.GetString() : null;
        return ApplicationBackgroundOperations.RunAsync(BackgroundKind, state.Title, job.ProjectId, job,
            attempt => ExecuteAsync(job, checkpoint, identity =>
            {
                checkpoint = identity;
                ApplicationBackgroundOperations.Current?.SaveCheckpoint(identity);
            }, attempt), token, state);
    }

    private async Task<ThrowingGameProjectileTextures> ExecuteAsync(Job job, string? checkpoint,
        Action<string> saveCheckpoint, CancellationToken token)
    {
        if (job.EngineSetId != EngineSetSelection.ActiveId)
            throw new BackgroundOperationWaitingException("Generation.Qwen.EngineSetRequired");
        var model = ThrowingGameProjects.ImageModel(job.ImageModelId);
        if (!ImageGenerationCatalog.SupportsEngineSet(model, job.EngineSetId))
            throw new BackgroundOperationWaitingException("Generation.Qwen.EngineSetRequired");
        var usesAtlas = job.Atlas == ThrowingGameProjectileAtlas.Version;
        var cards = await components.PrepareArtistAsync(model.Id, images: usesAtlas, download: false, null, token)
            ?? throw new BackgroundOperationWaitingException("Generation.DownloadRequired");
        var identity = ThrowingGameExpansion.ComponentIdentity(cards);
        if (checkpoint is not null && checkpoint != identity)
            throw new BackgroundOperationFailedException("ProfessionalImages.ResumeComponentsChanged");
        saveCheckpoint(identity);
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(null);

        var files = ResultPaths(job.Id, job.Atlas);
        var session = Path.Combine(Workspace(job.Id), "runtime");
        SafeUpdatePath.RejectLinks(session);
        ImageGenerationSessionStore.EnsureInitialized(session, job.Id);
        var revision = VisualComponents.ArtistRevision(model.Id, cards);
        await using var resident = IdeogramSession.Supports(model.Id) ? new ImageGenerationResident() : null;
        var runtime = new ImageGenerationRuntime(new ImageGenerationNativeWorker(null, resident));
        await DrawAsync(job.Id, job.MetalSeed, "metal finish", files.Metal, wood: false);
        await DrawAsync(job.WoodId, job.WoodSeed, "wood grain running along the long axis", files.Wood, wood: true);
        return files;

        async Task DrawAsync(string id, int seed, string material, string destination, bool wood)
        {
            var prompt = usesAtlas
                ? $"Paint an opaque {material} on all solid islands of the supplied 2D game UV layout. "
                  + "The islands are the exact flat front, back and rim of a fixed mesh. "
                  + "Keep every island and silhouette in the exact same position and size. Fill them completely through their edges. "
                  + "Keep the bright pink space between islands. Flat albedo, no separate object, perspective, shadows, text or transparency. "
                  + $"Art direction: {job.Style}"
                : $"Flat seamless game material, {material}, opaque from edge to edge, no object or background. Art direction: {job.Style}";
            var guide = Path.Combine(session, wood ? "wood-layout.png" : "metal-layout.png");
            if (usesAtlas && !File.Exists(guide))
                await Task.Run(() => ThrowingGameExpansion.WritePng(guide,
                    ThrowingGameProjectileAtlas.Guide(Size, wood, token), null, token), token);
            var request = new ImageGenerationRequest(id, model.Id, prompt, Size, Size, [seed], components.Root, session)
            {
                EngineSetId = job.EngineSetId, SubmittedAt = job.SubmittedAt,
                ReferenceImages = usesAtlas ? [guide] : [],
                Initialization = usesAtlas && !IdeogramSession.Supports(model.Id) ? new ImageGenerationInitialization(guide, .62) : null,
                Metadata = new(ImageGenerationMetadata.Author(null), Scenario) { ArtistRevision = revision }
            };
            var turn = await runtime.RunAsync(request, cards, null, token, recordBackgroundCheckpoint: false);
            var result = turn.Results.Single();
            if (result.ProcessingError is { } problem) throw new BackgroundOperationFailedException(problem);
            var receipt = result.Runtime ?? throw new BackgroundOperationFailedException("Generation.InvalidImage");
            var generated = ImageGenerationSessionStore.ResultPath(request, result.Index);
            var fields = ImageGenerationMetadata.ForOutput(PngTextMetadata.Read(generated), request,
                Size, Size, ImageRasterScaler.Algorithm(Size, Size, Size, Size)).ToDictionary();
            fields["LOPATA.Provenance"] = new OutputProvenance
            {
                Scenario = Scenario, CreatedUtc = job.SubmittedAt,
                Models = [new(model.Id, model.Name, receipt.ArtistRevision ?? revision ?? "", material)]
            }.Json();
            await Task.Run(() =>
            {
                var source = ThrowingGamePerspectiveRaster.ReadImage(generated, Size);
                var covered = ThrowingGameProjectileTextureCoverage.Fill(source, wood, usesAtlas, token);
                var opaque = Path.Combine(session, wood ? "wood-covered.png" : "metal-covered.png");
                ThrowingGameExpansion.WritePng(opaque, covered, null, token);
                if (usesAtlas) fields["LOPATA.ProjectileAtlas"] = job.Atlas.ToString(System.Globalization.CultureInfo.InvariantCulture);
                ImageRasterScaler.SavePng(opaque, destination, Size, Size, fields, token);
            }, token);
        }
    }

    private static Job ReadJob(BackgroundOperationState state)
    {
        var job = state.Input.Deserialize<Job>() ?? throw new InvalidDataException("Generation.InvalidInput");
        Validate(job);
        if (job.Id != state.Id || job.ProjectId != state.Project) throw new InvalidDataException("Generation.InvalidInput");
        return job;
    }

    private static void Validate(Job job)
    {
        if (!Guid.TryParseExact(job.Id, "N", out _) || !Guid.TryParseExact(job.ProjectId, "N", out _)
            || !Guid.TryParseExact(job.WoodId, "N", out _) || job.Style is null or { Length: > MaximumStyle }
            || job.Atlas is not (0 or ThrowingGameProjectileAtlas.Version))
            throw new InvalidDataException("Generation.InvalidInput");
    }

    private static string Workspace(string id) =>
        ManagedWorkStorage.Current.Job("ThrowingGames/ProjectileTextures", id, temporary: true);

    private static ThrowingGameProjectileTextures ResultPaths(string id, int atlas)
    {
        var folder = Workspace(id);
        var metal = Path.Combine(folder, "metal.png");
        var wood = Path.Combine(folder, "wood.png");
        SafeUpdatePath.RejectLinks(metal);
        SafeUpdatePath.RejectLinks(wood);
        return new(metal, wood, atlas);
    }
}
