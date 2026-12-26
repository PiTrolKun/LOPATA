using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.VideoPreparation;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal sealed record SongClipPortablePlan(int CompletedScenes, IReadOnlyDictionary<string, string> Files, byte[] Metadata,
    IReadOnlyDictionary<string, string> Hashes);

/// <summary>Transfer completed H3 scenes. A receiving PC constructs a new attempt from its own project and environment.</summary>
internal static partial class SongClipPortableCheckpoint
{
    private const int MaxMetadata = 32 * 1024 * 1024;
    private static InvalidDataException Mismatch() => new(SongClipMontageProtocol.Mismatch);

    // Keep the worker's canonical JSON as text. Reformatting its numbers would change receipt hashes.
    private sealed record Payload(int Schema, string Version, DateTimeOffset StartedUtc, string Components,
        long Seed, int UltraMotionRevision, bool CodecOpsd, bool MaintenanceComfy, double Elapsed,
        MusicPerformedLine[]? ConfirmedTiming, bool PartialLyricTiming, string? ConfirmedAudioHash,
        SongClipApprovedScript Script, OutputModelUse[] RendererModels, string State, string[] Receipts, int UltraImprovementRevision = 0);

    internal static async Task<SongClipPortablePlan?> PrepareAsync(SongClipStore store, SongClipProject project,
        CancellationToken token, BackgroundOperationController? controller = null)
    {
        token.ThrowIfCancellationRequested();
        controller ??= ApplicationBackgroundOperations.Current;
        if (controller is null || project.LibraryVersion != 1 || project.NewDirection != true
            || !Guid.TryParseExact(project.PendingAttemptId, "N", out _)
            || project.LastRun is not { } run || run.Id != project.PendingAttemptId
            || run.Version != MusicSongMetadata.AppVersion)
            return null;

        try
        {
            var operation = controller.PausedOperations.SingleOrDefault(item =>
                item.Kind == H3MusicRunner.Kind && item.Project == project.Id
                && item.Input.Deserialize<SongClipAttempt>()?.Id == project.PendingAttemptId);
            if (operation is null) return null;
            var job = store.Resolve(project.Id, "attempts/" + project.PendingAttemptId);
            var snapshot = await ReadAsync(Path.Combine(job, "snapshot.json"), token);
            using var document = JsonDocument.Parse(snapshot);
            if (!JsonElement.DeepEquals(document.RootElement, operation.Input)) return null;
            var attempt = document.RootElement.Deserialize<SongClipAttempt>() ?? throw Mismatch();
            ValidateAttempt(project, attempt);
            var cards = H3MontageRunner.BindingCards(attempt);
            var binding = Path.Combine(job, "montage-input-binding.json");
            SafeUpdatePath.RejectLinks(binding);
            if (!File.Exists(binding) || await H3MontageBinding.EnsureAsync(attempt, store, job, cards, token) is not null)
                return null;

            var script = attempt.ApprovedScript ?? await FrozenAutomaticAsync(attempt, store, job, token);
            var plan = await script.ValidateForArchiveAsync(attempt, store, token);
            var state = await ReadAsync(Path.Combine(job, "montage-state.json"), token);
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            var receipts = new List<string>();
            var size = state.Length;
            for (int i = 1; i <= plan.Shots.Length; ++i)
            {
                var path = Path.Combine(job, "montage-clips", $"{i:D6}.json");
                if (!File.Exists(path)) break; // an orphan MP4 is never a commit
                var receipt = await ReadAsync(path, token);
                size += receipt.Length;
                if (size > MaxMetadata) return null;
                receipts.Add(receipt);
                files.Add($"{i:D6}.mp4", Path.ChangeExtension(path, ".mp4"));
            }
            if (receipts.Count == 0) return null;

            var payload = new Payload(1, run.Version, run.StartedUtc, Components(attempt, cards),
                attempt.Settings.Seed, attempt.UltraMotionRevision, attempt.CodecOpsd, attempt.MaintenanceComfy,
                operation.ElapsedSeconds, attempt.ConfirmedTiming, attempt.PartialLyricTiming, attempt.ConfirmedAudioHash,
                script, RendererModels(attempt, cards), state, receipts.ToArray(), attempt.UltraImprovementRevision);
            var hashes = await CheckScenesAsync(store, attempt, plan, payload, files, token);
            var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
            if (bytes.Length > MaxMetadata || !controller.PausedOperations.Any(item => item.Id == operation.Id)) return null;
            SongClipProjectArchive.CheckDocument(bytes);
            return new(receipts.Count, files, bytes, hashes);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or InvalidOperationException or ArgumentException or KeyNotFoundException or FormatException
            or OverflowException or NullReferenceException or IndexOutOfRangeException)
        {
            // Progress is optional. A regular project archive does not depend on these private artifacts.
            OwnedProcessRegistry.Log("song_clip_transfer_unavailable", "SongClip", detail: ex.GetType().Name);
            return null;
        }
    }

    private static void ValidateAttempt(SongClipProject project, SongClipAttempt attempt)
    {
        H3MontageRunner.ValidateSettings(attempt);
        if (!attempt.NewDirection || !SongClipModes.IsDeno(attempt) || attempt.DenoRevision != 1
            || attempt.PlanningVersion != 1 || attempt.TimingVersion != 1
            || attempt.ProjectId != project.Id || attempt.Id != project.PendingAttemptId
            || attempt.Model != project.Model || attempt.Song != project.Song || attempt.Name != project.Name
            || attempt.Reference != project.Reference || !SongClipReferences.Same(attempt.References, project.References)
            || attempt.Lyrics != project.Lyrics || attempt.Timings != project.Timings
            || attempt.Settings != Settings(project, attempt.Settings.Seed)
            || attempt.UltraMotionRevision != SongClipUltraMotion.RevisionFor(attempt.Settings.Deno?.UltraProfile)
            || attempt.CodecOpsd && !SongClipDenoCodecOpsd.Eligible(attempt))
            throw Mismatch();
    }

    private static SongClipSettings Settings(SongClipProject project, long seed)
    {
        if (seed is < 0 or >= (1L << 53) || project.Settings.Deno is not { } deno) throw Mismatch();
        return project.Settings with
        {
            Seed = seed,
            Deno = deno.LipSync.HasValue ? deno : deno with { LipSync = SongClipLipSync.Gentle }
        };
    }

    private static string Components(SongClipAttempt attempt, ManagedModelArtifactCard[] cards) =>
        SongClipMontageProtocol.Hash(new
        {
            adapters = H3MontageBinding.IdentityAdapters(attempt),
            models = cards.OrderBy(card => card.ModelArtifactId, StringComparer.Ordinal).Select(card => new
            {
                card.ModelArtifactId,
                card.Revision,
                files = card.Files.OrderBy(file => file.RelativePath, StringComparer.Ordinal)
                    .Select(file => new { file.RelativePath, file.SizeBytes, file.Sha256 })
            })
        });

    private static OutputModelUse[] RendererModels(SongClipAttempt attempt, ManagedModelArtifactCard[] cards) =>
        [.. H3MusicRunner.Facts(cards),
            new(H3MontageComponents.SourceId, "H3 Any Song montage", H3MontageComponents.SourceRevision, "montage routing"),
            .. (attempt.Settings.Deno?.UltraProfile is { } profile
                ? SongClipUltraComponents.Extras(attempt.ModelsRoot, profile, attempt.UltraImprovementRevision).Select(card =>
                    new OutputModelUse(card.ModelArtifactId, card.DisplayName, card.Revision, SongClipUltraImprovements.Role(card.ModelArtifactId, profile)))
                : Enumerable.Empty<OutputModelUse>())];

    internal static Task<string> SourceBindingAsync(SongClipAttempt attempt, SongClipStore store,
        SongClipMontageAnalysis source, CancellationToken token) =>
        SongClipMontagePlanning.SourceHashAsync(attempt with { Settings = attempt.Settings with { Seed = 0 } },
            store, source, token, SongClipScreenwriter.Kind);

    private static async Task<SongClipApprovedScript> FrozenAutomaticAsync(SongClipAttempt attempt, SongClipStore store,
        string job, CancellationToken token)
    {
        var analysis = JsonSerializer.Deserialize<SongClipMontageAnalysis>(
            await ReadAsync(Path.Combine(job, "montage-analysis.json"), token)) ?? throw Mismatch();
        var input = await SongClipMontagePlanning.SourceHashAsync(attempt, store, analysis, token, null);
        var path = store.Resolve(attempt.ProjectId, "direction/" + attempt.Id + "/render.json");
        SafeUpdatePath.RejectLinks(path);
        var original = JsonSerializer.Deserialize<SongClipMontagePlan>(
            await ReadAsync(Path.Combine(job, "montage-plan.json"), token)) ?? throw Mismatch();
        var production = await SongClipDirectionProduction.RenderInputAsync(attempt, store, original, token);
        production.Story.Validate(input, true);
        production.Board.Validate(analysis);
        var fingerprint = SongClipMontageProtocol.Hash(new { input, production });
        SafeUpdatePath.RejectLinks(Path.Combine(job, "montage-plan-binding.json"));
        var source = production.Board.Analysis;
        var plan = await SongClipMontagePlanning.ReadAsync(attempt, job, source, fingerprint, token) ?? throw Mismatch();
        if (SongClipDeno.IsSituational(attempt)) plan = SongClipSceneTurbo.Freeze(plan);
        return new(source, plan, await SourceBindingAsync(attempt, store, source, token), production.Models(attempt).ToArray())
        {
            EnglishPrompts = true,
            ScoreBoard = SongClipScoreMemory.Enabled(production.Board) ? production.Board : null
        };
    }

    private static async Task<string> ReadAsync(string path, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(path);
        if (new FileInfo(path).Length is <= 0 or > MaxMetadata) throw Mismatch();
        return await File.ReadAllTextAsync(path, token);
    }
}
