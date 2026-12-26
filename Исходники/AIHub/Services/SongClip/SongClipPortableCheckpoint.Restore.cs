using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal static partial class SongClipPortableCheckpoint
{
    // Called entirely inside the importer's private staging root. A failure discards that root.
    internal static async Task RestoreAsync(SongClipStore store, SongClipProject project, byte[] metadata,
        IReadOnlyDictionary<string, string> files, string modelsRoot, int connections, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (project.LibraryVersion != 1 || project.NewDirection != true || project.PendingAttemptId != ""
            || project.Results.Count != 0 || !Path.IsPathFullyQualified(modelsRoot) || connections < 1)
            throw Mismatch();
        SongClipProjectArchive.CheckDocument(metadata);
        var payload = JsonSerializer.Deserialize<Payload>(metadata, new JsonSerializerOptions
        {
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        }) ?? throw Mismatch();
        if (payload.Schema != 1 || payload.Version != MusicSongMetadata.AppVersion
            || payload.Script is not { EnglishPrompts: true } || payload.Receipts is not { Length: > 0 }
            || payload.Receipts.Length != files.Count || !double.IsFinite(payload.Elapsed) || payload.Elapsed < 0
            || payload.Elapsed >= TimeSpan.MaxValue.TotalSeconds || payload.StartedUtc == default)
            throw Mismatch();

        var id = Guid.NewGuid().ToString("N");
        var attempt = new SongClipAttempt(id, project.Id, project.Song, project.Reference, project.Name,
            project.Lyrics, project.Timings, Settings(project, payload.Seed), modelsRoot, connections)
        {
            Model = project.Model,
            NewDirection = true,
            References = project.References,
            PlanningVersion = 1,
            TimingVersion = 1,
            DenoRevision = 1,
            ConfirmedTiming = payload.ConfirmedTiming,
            PartialLyricTiming = payload.PartialLyricTiming,
            ConfirmedAudioHash = payload.ConfirmedAudioHash,
            ApprovedScript = payload.Script,
            UltraMotionRevision = payload.UltraMotionRevision,
            UltraImprovementRevision = payload.UltraImprovementRevision,
            MaintenanceComfy = payload.MaintenanceComfy,
            CodecOpsd = payload.CodecOpsd,
            ManagedCodecOpsd = payload.CodecOpsd && !SongClipDenoCodecOpsd.HasLocalBundle()
        };
        var job = SafeUpdatePath.Resolve(store.Folder(project.Id), "attempts/" + id);
        if (Directory.Exists(job)) throw Mismatch();
        project.PendingAttemptId = id;
        ValidateAttempt(project, attempt);
        var cards = H3MontageRunner.BindingCards(attempt);
        if (payload.Components != Components(attempt, cards)
            || !RendererModels(attempt, cards).SequenceEqual(payload.RendererModels)) throw Mismatch();

        var plan = await payload.Script.ValidateForArchiveAsync(attempt, store, token);
        var incoming = SafeUpdatePath.Resolve(store.Folder(project.Id), "incoming");
        foreach (var (key, path) in files)
            if (!string.Equals(SafeUpdatePath.Resolve(incoming, key), path, StringComparison.OrdinalIgnoreCase))
                throw Mismatch();
        await CheckScenesAsync(store, attempt, plan, payload, files, token);

        // Create the destination binding while the job is still empty. Never copy request.json,
        // worker-result.json, a foreign snapshot or an input-binding file from the sending PC.
        store.EnsureAttemptSnapshot(attempt);
        await H3MontageBinding.EnsureAsync(attempt, store, job, cards, token);
        await File.WriteAllTextAsync(Path.Combine(job, "montage-state.json"), payload.State, token);
        var clips = SafeUpdatePath.Resolve(job, "montage-clips");
        Directory.CreateDirectory(clips);
        for (int i = 1; i <= payload.Receipts.Length; ++i)
        {
            token.ThrowIfCancellationRequested();
            var name = $"{i:D6}.mp4";
            var source = files[name];
            SafeUpdatePath.RejectLinks(source);
            var target = SafeUpdatePath.Resolve(clips, name);
            File.Move(source, target, overwrite: false);
            await File.WriteAllTextAsync(Path.ChangeExtension(target, ".json"), payload.Receipts[i - 1], token);
        }
        SongClipStore.Atomic(Path.Combine(job, "elapsed.json"), payload.Elapsed);
        project.RecordRun(attempt, "paused");
        project.LastRun = project.LastRun! with { StartedUtc = payload.StartedUtc, Version = payload.Version };
    }

    // Only after the independent project has moved to its final location.
    internal static void RegisterPaused(SongClipStore store, SongClipProject project, BackgroundOperationController? controller)
    {
        if (controller is null || project.LastRun?.State != "paused"
            || !Guid.TryParseExact(project.PendingAttemptId, "N", out _)) throw Mismatch();
        var job = store.Resolve(project.Id, "attempts/" + project.PendingAttemptId);
        var attempt = JsonSerializer.Deserialize<SongClipAttempt>(
            File.ReadAllText(SafeUpdatePath.Resolve(job, "snapshot.json"))) ?? throw Mismatch();
        ValidateAttempt(project, attempt);
        var elapsed = JsonSerializer.Deserialize<double>(File.ReadAllText(SafeUpdatePath.Resolve(job, "elapsed.json")));
        var title = attempt.Settings.Deno?.UltraProfile is { } profile
            ? SongClipUltra.Title + " " + profile : SongClipDeno.Title;
        controller.RegisterImportedPause(H3MusicRunner.Kind, title, project.Id, attempt, elapsed);
    }
}
