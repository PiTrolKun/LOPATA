using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services.VisualScenario;
using Lopata.Updates;

namespace AIHub.Services.ProfessionalImages;

internal enum ProfessionalImageOperation { Generate, Edit }

internal sealed record ProfessionalImageMove(ProfessionalImageRegion Selection, ProfessionalImageRegion Target,
    string VersionName, string? SelectionModelId = null, string? SelectionModelRevision = null, double Angle = 0);

internal sealed record ProfessionalImageJob(string Id, string ProjectId, string ProjectFolder,
    ProfessionalImageOperation Operation, string ModelId, string Prompt, int Width, int Height, long Seed,
    string[] ReferenceImages, string? Author = null, string? EngineSetId = null, string? SourceVersionId = null,
    ProfessionalImageRegion? Restriction = null, string? OriginalPrompt = null, DateTimeOffset? SubmittedAt = null,
    string[]? ReferenceRoles = null, ProfessionalImageObjectOrigin?[]? ReferenceOrigins = null,
    ProfessionalImageExpansion? Expansion = null, string? EditorPreset = null, ProfessionalImageMove? ObjectMove = null,
    bool WithoutBackground = false, bool AllowPinnedSelection = false,
    bool ApplyOnCompletion = false, string? BasisAtSubmissionId = null, bool FitSceneObjectToArea = false);

internal sealed record ProfessionalImageRun(ProfessionalImageCandidate? Candidate, string Path, ImageGenerationRequest? Request,
    ImageGenerationRuntimeReceipt? Receipt, IReadOnlyDictionary<string, string> Components, ProfessionalImageVersion? MovedVersion = null);

internal sealed class ProfessionalImageExecutor(VisualComponents components, ProfessionalImageStore store,
    IImageGenerationWorker? worker = null)
{
    private sealed record Checkpoint(string JobId, string[] ReferenceHashes,
        IReadOnlyDictionary<string, string> Components, string? CandidateId = null,
        ProfessionalImageMove? ObjectMove = null, string? MovedVersionId = null);

    internal const string BackgroundKind = "image_generation.professional";
    internal const string Scenario = "image-generation/professional";
    internal static IReadOnlyList<string> Profiles { get; } =
        Array.AsReadOnly(new[] { VisualComponents.Turbo, VisualComponents.Base, VisualComponents.Realism });

    internal static bool SupportsTransparency(string modelId) => modelId is VisualComponents.Turbo or VisualComponents.Base;

    internal static (int Width, int Height) Fit(string modelId, int width, int height, int? longestSide = null)
    {
        var model = GetProfile(modelId);
        if (width < 1 || height < 1) throw new ArgumentException("Generation.InvalidInput");
        return VisualComponents.ArtistSize(model, width, height, longestSide ?? Math.Max(width, height));
    }

    internal Task<IReadOnlyList<ManagedModelArtifactCard>?> PrepareAsync(string modelId, ProfessionalImageOperation operation,
        bool download, IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token, bool hasReferences = false)
    {
        _ = GetProfile(modelId);
        if (!Enum.IsDefined(operation)) throw new ArgumentException("Generation.InvalidInput");
        return components.PrepareArtistAsync(modelId, operation == ProfessionalImageOperation.Edit || hasReferences, download, progress, token);
    }

    internal Task<ProfessionalImageRun> RunAsync(ProfessionalImageJob job, IReadOnlyList<ManagedModelArtifactCard> cards,
        IProgress<BitmapSource>? frames, CancellationToken token, string title = "Профессиональный генератор")
    {
        if (!Guid.TryParseExact(job.Id, "N", out _) || !Path.IsPathFullyQualified(job.ProjectFolder))
            throw new ArgumentException("Generation.InvalidInput");
        job = job with
        {
            EngineSetId = job.EngineSetId ?? EngineSetSelection.ActiveId,
            SubmittedAt = job.SubmittedAt ?? DateTimeOffset.UtcNow
        };
        var state = new BackgroundOperationState
        {
            Id = job.Id, Kind = BackgroundKind, Title = title, Project = job.ProjectFolder,
            Input = JsonSerializer.SerializeToElement(job)
        };
        return RunAsync(job, cards, frames, state, token);
    }

    internal async Task RestoreAsync(BackgroundOperationState state, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        var job = state.Input.Deserialize<ProfessionalImageJob>();
        if (state.Kind != BackgroundKind || job is null || state.Id != job.Id || state.Project != job.ProjectFolder
            || job.EngineSetId is null || job.SubmittedAt is null || !Guid.TryParseExact(job.Id, "N", out _)
            || !Path.IsPathFullyQualified(job.ProjectFolder))
            throw new InvalidDataException("Generation.InvalidInput");
        if (job.ObjectMove is not null)
        {
            var checkpoint = state.Checkpoint?.Deserialize<Checkpoint>();
            ValidateMoveCheckpoint(job, checkpoint);
            var (project, source) = OpenJobSource(job);
            if (FindCompletedMove(job, project, source!) is { } completed)
            {
                var restored = state with { Checkpoint = JsonSerializer.SerializeToElement(CompletedMoveCheckpoint(job, checkpoint, completed)) };
                await ApplicationBackgroundOperations.RunAsync(BackgroundKind, state.Title, state.Project, job,
                    _ => Task.FromResult(completed), token, restored);
                return;
            }
        }
        if (job.EngineSetId != EngineSetSelection.ActiveId)
            throw new BackgroundOperationWaitingException("Generation.Qwen.EngineSetRequired");
        var renderOperation = job.FitSceneObjectToArea ? ProfessionalImageOperation.Generate : job.Operation;
        var cards = await PrepareAsync(job.ModelId, renderOperation, false, null, token, job.ReferenceImages.Length > 0);
        if (cards is null) throw new BackgroundOperationWaitingException("Generation.DownloadRequired");
        await RunAsync(job, cards, null, state, token);
    }

    private Task<ProfessionalImageRun> RunAsync(ProfessionalImageJob job, IReadOnlyList<ManagedModelArtifactCard> cards,
        IProgress<BitmapSource>? frames, BackgroundOperationState state, CancellationToken token)
    {
        var checkpoint = state.Checkpoint?.Deserialize<Checkpoint>();
        void SaveCheckpoint(Checkpoint next)
        {
            ApplicationBackgroundOperations.Current?.SaveCheckpoint(next);
            checkpoint = next;
        }
        return ApplicationBackgroundOperations.RunAsync(BackgroundKind, state.Title, state.Project, job,
            attempt => ExecuteAsync(job, cards, frames, checkpoint, SaveCheckpoint, attempt), token, state);
    }

    private async Task<ProfessionalImageRun> ExecuteAsync(ProfessionalImageJob job,
        IReadOnlyList<ManagedModelArtifactCard> cards, IProgress<BitmapSource>? frames, Checkpoint? checkpoint,
        Action<Checkpoint> saveCheckpoint, CancellationToken token)
    {
        var (project, source) = OpenJobSource(job);
        ValidateMoveCheckpoint(job, checkpoint);
        if (job.ObjectMove is not null && FindCompletedMove(job, project, source!) is { } completed)
        {
            saveCheckpoint(CompletedMoveCheckpoint(job, checkpoint, completed));
            return completed;
        }

        var model = GetProfile(job.ModelId);
        if (job.EngineSetId is null || !ImageGenerationCatalog.SupportsEngineSet(model, job.EngineSetId))
            throw new BackgroundOperationFailedException("Generation.Qwen.EngineSetRequired");
        var references = job.ReferenceImages;
        if (job.ObjectMove is { } move)
        {
            var input = await Task.Run(() => ValidateMove(() => store.CreateObjectRestoreInput(project, source!, move, job.Id, token)), token);
            references = [input];
        }
        else if (job.Expansion is { } expansion)
        {
            if (source is null || job.Restriction is not { MaskSha256: null } restriction
                || !IsValidExpansion(job, model, source, restriction, expansion))
                throw new BackgroundOperationFailedException("Generation.InvalidInput");
            var input = await Task.Run(() => store.CreateExpansionInput(project, source, expansion, token), token);
            references = [input, .. references];
        }
        else if (source is not null)
        {
            if (job.Restriction is { } area && !area.Fits(source.Width, source.Height))
                throw new BackgroundOperationFailedException("Generation.InvalidInput");
            if (job.Restriction is { MaskSha256: not null } mask)
                _ = store.ReadMask(project, mask, source.Width, source.Height);
            if (!job.FitSceneObjectToArea) references = [store.GetAssetPath(project, source), .. references];
        }
        var sessionDirectory = Path.Combine(Path.GetFullPath(job.ProjectFolder), "runtime");
        var revision = VisualComponents.ArtistRevision(job.ModelId, cards);
        var prompt = job.WithoutBackground
            ? "This is an RGBA image with transparency. " + job.Prompt + "\nThe image has alpha channel and the background is transparent."
            : job.Prompt;
        var request = new ImageGenerationRequest(job.Id, model.Id, prompt, job.Width, job.Height,
            [job.Seed], components.Root, sessionDirectory)
        {
            EngineSetId = job.EngineSetId, SubmittedAt = job.SubmittedAt,
            ReferenceImages = references.Select(path => ResolveReference(job.ProjectFolder, path)).ToArray(),
            Metadata = new(ImageGenerationMetadata.Author(job.Author), Scenario) { ArtistRevision = revision }
        };
        ImageGenerationCatalog.Validate(request);
        var (provenance, hashes) = await BuildParametersAsync(job, request, model, source, token);
        if (checkpoint is not null && !checkpoint.ReferenceHashes.SequenceEqual(hashes))
            throw new BackgroundOperationFailedException("Generation.ReferenceChanged");
        var componentIdentity = ComponentIdentity(cards);
        if (checkpoint is not null && (checkpoint.Components.Count != componentIdentity.Count
            || checkpoint.Components.Any(entry => componentIdentity.GetValueOrDefault(entry.Key) != entry.Value)))
            throw new BackgroundOperationFailedException("ProfessionalImages.ResumeComponentsChanged");
        checkpoint ??= new(job.Id, hashes, componentIdentity, ObjectMove: job.ObjectMove);
        saveCheckpoint(checkpoint);
        SafeUpdatePath.RejectLinks(sessionDirectory);
        ImageGenerationSessionStore.EnsureInitialized(sessionDirectory, job.ProjectId);
        EnsureMatchingCheckpoint(request);

        if (worker is null) await ApplicationBackgroundOperations.RetireModelsExceptAsync(null);
        var runtime = new ImageGenerationRuntime(worker ?? new ImageGenerationNativeWorker(frames));
        var turn = await runtime.RunAsync(request, cards, null, token, recordBackgroundCheckpoint: false);
        var result = turn.Results.Single();
        if (result.ProcessingError is { } error) throw new BackgroundOperationFailedException(error);
        var receipt = result.Runtime ?? throw new BackgroundOperationFailedException("Generation.InvalidImage");
        var path = ImageGenerationSessionStore.ResultPath(request, result.Index);
        var parameters = provenance.Parameters.ToDictionary(entry => entry.Key, entry => entry.Value);
        parameters["runtimeBackend"] = receipt.Backend;
        parameters["runtimeVersion"] = receipt.RuntimeVersion;
        if (receipt.Placement is { } placement) parameters["placement"] = placement;
        if (receipt.Schedule is { } schedule) parameters["schedule"] = schedule;
        provenance = provenance with
        {
            EngineSet = receipt.EngineSetId, EngineRevision = receipt.BackendCommit,
            ModelRevision = receipt.ArtistRevision ?? revision, Components = componentIdentity, Parameters = parameters
        };

        var published = await Task.Run(() => PublishResult(job, source, path, request, provenance, receipt, token), token);
        saveCheckpoint(checkpoint with { CandidateId = published.Candidate?.Id, MovedVersionId = published.MovedVersion?.Id });
        return published;
    }

    private ProfessionalImageRun PublishResult(ProfessionalImageJob job, ProfessionalImageVersion? source,
        string path, ImageGenerationRequest request, ProfessionalImageProvenance provenance,
        ImageGenerationRuntimeReceipt receipt, CancellationToken token)
    {
        var width = job.Expansion?.Width ?? source?.Width ?? request.Width;
        var height = job.Expansion?.Height ?? source?.Height ?? request.Height;
        if (!job.FitSceneObjectToArea && (width != request.Width || height != request.Height))
        {
            var normalizedPath = Path.Combine(request.SessionDirectory, job.Id + ".canvas.png");
            SafeUpdatePath.RejectLinks(path);
            var algorithm = ImageRasterScaler.Algorithm(request.Width, request.Height, width, height);
            var metadata = ImageGenerationMetadata.ForOutput(PngTextMetadata.Read(path), request, width, height, algorithm);
            ImageRasterScaler.SavePng(path, normalizedPath, width, height, metadata, token);
            path = normalizedPath;
        }
        token.ThrowIfCancellationRequested();
        // The user can edit other parts of the project while a queued job is waiting to attach.
        var project = store.Open(job.ProjectFolder, makeCurrent: false);
        if (project.Id != job.ProjectId) throw new BackgroundOperationFailedException("Generation.InvalidInput");
        if (source is not null)
        {
            var sourceId = source.Id;
            var sourceAsset = source.Asset;
            source = project.Versions.FirstOrDefault(version => version.Id == sourceId)
                ?? throw new BackgroundOperationFailedException("Visual.MissingImage");
            if (job.ObjectMove is not null && source.Asset != sourceAsset)
                throw new BackgroundOperationFailedException("ProfessionalImage.MoveObjectStale");
        }
        token.ThrowIfCancellationRequested();
        if (job.ObjectMove is { } move)
        {
            var version = ValidateMove(() => store.PublishRestoredObjectMove(project, source!, move, job.Id, path, provenance, token));
            return new(null, store.GetAssetPath(project, version), request, receipt, provenance.Components, version);
        }
        var candidate = store.AddCandidate(project, source, path, provenance, job.Restriction, job.Id,
            expansion: job.Expansion, transparentLayer: job.WithoutBackground, fitForegroundToArea: job.FitSceneObjectToArea);
        if (job.ApplyOnCompletion)
        {
            token.ThrowIfCancellationRequested();
            store.TryApplyResult(project, candidate, job.BasisAtSubmissionId);
        }
        return new(candidate, store.GetAssetPath(project, candidate), request, receipt, provenance.Components);
    }

    private (ProfessionalImageProject Project, ProfessionalImageVersion? Source) OpenJobSource(ProfessionalImageJob job)
    {
        if (job.WithoutBackground && !SupportsTransparency(job.ModelId))
            throw new BackgroundOperationFailedException("ProfessionalImage.IdeogramOpaque");
        var project = store.Open(job.ProjectFolder, makeCurrent: false);
        if (project.Id != job.ProjectId || job.ReferenceImages is null || !Enum.IsDefined(job.Operation)
            || job.SourceVersionId is not null && job.Operation != ProfessionalImageOperation.Edit
            || job.Restriction is not null && job.SourceVersionId is null
            || job.AllowPinnedSelection && (job.Expansion is not null || job.Restriction is null || job.ObjectMove is not null)
            || job.ReferenceRoles is { } roles && roles.Length != job.ReferenceImages.Length
            || job.ReferenceOrigins is { } origins && origins.Length != job.ReferenceImages.Length)
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        var source = project.Versions.FirstOrDefault(version => version.Id == job.SourceVersionId);
        if (job.Operation == ProfessionalImageOperation.Edit && source is null)
            throw new BackgroundOperationFailedException("Visual.MissingImage");
        if (IdeogramSession.Supports(job.ModelId) &&
            job.ReferenceImages.Length + (source is null ? 0 : 1) > VisualComponents.ImageLimit(job.ModelId))
            throw new BackgroundOperationFailedException("ProfessionalImage.IdeogramReferences");
        if (job.FitSceneObjectToArea && (source is null || job.Restriction is null || !job.WithoutBackground ||
            job.EditorPreset != "PlaceOverlay" || job.Expansion is not null || job.ObjectMove is not null))
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        if (job.ObjectMove is not null &&
            (source is null || job.ReferenceImages.Length != 0 || job.Restriction is not null || job.Expansion is not null || job.WithoutBackground
                || (job.Width, job.Height) != Fit(job.ModelId, source.Width, source.Height)))
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        return (project, source);
    }

    private ProfessionalImageRun? FindCompletedMove(ProfessionalImageJob job, ProfessionalImageProject project, ProfessionalImageVersion source)
    {
        var version = ValidateMove(() => store.FindRestoredObjectMove(project, source, job.ObjectMove!, job.Id));
        if (version is null) return null;
        var provenance = version.Provenance!;
        if (provenance.ModelId != job.ModelId || provenance.Seed != job.Seed || provenance.Prompt != job.Prompt)
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        var path = store.GetAssetPath(project, version);
        // The committed version remains authoritative if the temporary model outputs have been cleaned up.
        ImageGenerationTurn? turn = null;
        var sessionDirectory = Path.Combine(project.RootFolder, "runtime");
        try
        {
            SafeUpdatePath.RejectLinks(Path.Combine(sessionDirectory, "session.json"));
            turn = ImageGenerationSessionStore.Load(sessionDirectory).Turns?
                .FirstOrDefault(item => item?.Request?.Id == job.Id);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidDataException) { }
        return new(null, path, turn?.Request, turn?.Results?.FirstOrDefault(result => result?.Index == 0)?.Runtime,
            provenance.Components, version);
    }

    private static T ValidateMove<T>(Func<T> action)
    {
        try { return action(); }
        catch (Exception error) when ((error is InvalidDataException or InvalidOperationException)
            && error.Message is "ProfessionalImage.MoveObjectInvalid" or "ProfessionalImage.MoveObjectStale"
                or "ProfessionalImage.MoveObjectProtected" or "ProfessionalImage.MoveObjectFillFailed" or "ProfessionalImages.NoChanges")
        {
            throw new BackgroundOperationFailedException(error.Message, error);
        }
    }

    private static void ValidateMoveCheckpoint(ProfessionalImageJob job, Checkpoint? checkpoint)
    {
        if (checkpoint is not null && (checkpoint.JobId != job.Id || checkpoint.ObjectMove != job.ObjectMove))
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
    }

    private static Checkpoint CompletedMoveCheckpoint(ProfessionalImageJob job, Checkpoint? checkpoint, ProfessionalImageRun completed)
    {
        var version = completed.MovedVersion!;
        checkpoint ??= new(job.Id, [version.Provenance!.Parameters["referenceSha256/0"]], completed.Components, ObjectMove: job.ObjectMove);
        return checkpoint with { MovedVersionId = version.Id };
    }

    private static bool IsValidExpansion(ProfessionalImageJob job, ImageGenerationModel model,
        ProfessionalImageVersion source, ProfessionalImageRegion restriction, ProfessionalImageExpansion expansion)
    {
        if (expansion.Width > model.MaximumSide || expansion.Height > model.MaximumSide
            || !restriction.Fits(expansion.Width, expansion.Height)
            || !new ProfessionalImageRegion(expansion.SourceX, expansion.SourceY, source.Width, source.Height)
                .Fits(expansion.Width, expansion.Height))
            return false;

        var sourceSelection = restriction with { X = restriction.X - expansion.SourceX, Y = restriction.Y - expansion.SourceY };
        return expansion == ProfessionalImageExpansion.FromSelection(source.Width, source.Height, sourceSelection)
            && (job.Width, job.Height) == Fit(job.ModelId, expansion.Width, expansion.Height);
    }

    private static string ResolveReference(string folder, string reference)
    {
        var full = Path.IsPathFullyQualified(reference) ? Path.GetFullPath(reference) : Path.GetFullPath(reference, folder);
        var relative = Path.GetRelativePath(folder, full);
        if (Path.IsPathFullyQualified(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || !File.Exists(full)) throw new FileNotFoundException("Visual.MissingImage");
        SafeUpdatePath.RejectLinks(full);
        return full;
    }

    private static void EnsureMatchingCheckpoint(ImageGenerationRequest request)
    {
        var saved = ImageGenerationSessionStore.Load(request.SessionDirectory).Turns
            .FirstOrDefault(turn => turn.Request.Id == request.Id)?.Request;
        if (saved is null) return;
        if (saved.ModelId != request.ModelId || saved.EngineSetId != request.EngineSetId || saved.Prompt != request.Prompt
            || saved.Width != request.Width || saved.Height != request.Height || !saved.Seeds.SequenceEqual(request.Seeds)
            || !saved.ReferenceImages.SequenceEqual(request.ReferenceImages, StringComparer.OrdinalIgnoreCase))
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
    }

    private static async Task<(ProfessionalImageProvenance Provenance, string[] Hashes)> BuildParametersAsync(ProfessionalImageJob job,
        ImageGenerationRequest request, ImageGenerationModel model, ProfessionalImageVersion? source, CancellationToken token)
    {
        var references = request.ReferenceImages.Select(path => Path.GetRelativePath(job.ProjectFolder, path).Replace('\\', '/')).ToArray();
        var parameters = new Dictionary<string, string>
        {
            ["originalPrompt"] = job.OriginalPrompt ?? request.Prompt,
            ["width"] = request.Width.ToString(CultureInfo.InvariantCulture),
            ["height"] = request.Height.ToString(CultureInfo.InvariantCulture),
            ["steps"] = model.Steps.ToString(CultureInfo.InvariantCulture),
            ["sampler"] = model.Sampler,
            ["cfg"] = model.Cfg.ToString(CultureInfo.InvariantCulture)
        };
        if (job.EditorPreset is { } preset) parameters["editorPreset"] = preset;
        if (job.WithoutBackground) parameters["withoutBackground"] = "true";
        if (job.AllowPinnedSelection) parameters["allowPinnedSelection"] = "true";
        var hashes = new string[references.Length];
        var start = job.Operation == ProfessionalImageOperation.Edit && !job.FitSceneObjectToArea ? 1 : 0;
        if (start == 1) parameters["referenceRole/0"] = job.ObjectMove is null ? "source" : "background-restoration-marker";
        if ((job.Expansion is not null || job.ObjectMove is not null || job.FitSceneObjectToArea) && source is not null)
        {
            parameters["sourceVersionId"] = source.Id;
            parameters["sourceAssetSha256"] = source.Asset.Sha256;
        }
        if (job.Expansion is { } expansion) parameters["expansion"] = JsonSerializer.Serialize(expansion);
        if (job.FitSceneObjectToArea) parameters["sceneObjectFitToArea"] = "true";
        if (job.ReferenceRoles is { } roles)
            for (var index = 0; index < roles.Length; index++)
                parameters[$"referenceRole/{index + start}"] = roles[index];
        if (job.ReferenceOrigins is { } origins)
            for (var index = 0; index < origins.Length; index++)
                if (origins[index] is { } origin)
                {
                    if (!origin.IsValid()) throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
                    parameters[$"referenceObject/{index + start}"] = JsonSerializer.Serialize(origin);
                }
        for (var index = 0; index < references.Length; index++)
        {
            await using var stream = File.OpenRead(request.ReferenceImages[index]);
            var hash = await SHA256.HashDataAsync(stream, token);
            hashes[index] = Convert.ToHexStringLower(hash);
            parameters[$"referenceSha256/{index}"] = hashes[index];
        }
        var provider = IdeogramSession.Supports(model.Id) ? "ComfyUI" : "stable-diffusion.cpp";
        return (new(job.Operation.ToString(), job.ModelId, provider, request.Prompt)
        { Seed = job.Seed, References = references, Parameters = parameters }, hashes);
    }

    private static Dictionary<string, string> ComponentIdentity(IReadOnlyList<ManagedModelArtifactCard> cards)
    {
        var result = new Dictionary<string, string>();
        foreach (var card in cards.Where(card => card.ModelArtifactId == IdeogramSession.RuntimeId
            || !ImageGenerationCatalog.IsRuntimeArtifact(card.ModelArtifactId)))
        {
            result[card.ModelArtifactId] = card.Revision;
            foreach (var file in card.Files.Where(file => !string.IsNullOrWhiteSpace(file.Sha256)))
                result[$"{card.ModelArtifactId}/{file.RelativePath.Replace('\\', '/')}"] = file.Sha256;
        }
        return result;
    }

    private static ImageGenerationModel GetProfile(string modelId) => Profiles.Contains(modelId)
        ? ImageGenerationCatalog.Get(modelId) : throw new ArgumentException("Generation.InvalidInput");
}
