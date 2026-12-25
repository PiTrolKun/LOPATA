using System.IO;
using System.Text.Json;

namespace AIHub.Services.SongClip;

internal static class SongClipApprovedResume
{
    // An emergency reset can retire the queue entry while leaving an unfinished
    // render in the project. Re-approval normally assigns a new ID and random seed.
    internal static SongClipAttempt Resolve(SongClipStore store, SongClipProject project, SongClipAttempt approved)
    {
        if (approved.ApprovedScript is not { } script || !approved.NewDirection || !SongClipModes.IsDeno(approved)
            || project.Id != approved.ProjectId || !Guid.TryParseExact(project.PendingAttemptId, "N", out _)
            || project.LastRun is not { } run || run.Id != project.PendingAttemptId || run.State == "ready"
            || project.Results.Any(result => result.Id == run.Id)) return approved;

        var job = store.Resolve(project.Id, "attempts/" + run.Id);
        if (!File.Exists(Path.Combine(job, "montage-clips", "000001.json"))) return approved;
        var path = Path.Combine(job, "snapshot.json");
        var prior = JsonSerializer.Deserialize<SongClipAttempt>(File.ReadAllText(path));
        if (prior is null || prior.Id != run.Id || prior.ProjectId != project.Id || prior.Settings is null)
            throw new InvalidDataException("SongClip.SnapshotMismatch");
        if (prior.ApprovedScript is null || prior.Settings.Seed < 0
            || project.Settings.Seed >= 0 && project.Settings.Seed != prior.Settings.Seed) return approved;

        // Compare the entire request, including the approved text, timing, actors,
        // render options and source binding. Only undo automatic randomization.
        if (script.Plan.InputHash != SongClipMontageProtocol.InputHash(approved, script.Analysis))
            throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var candidate = approved with { Id = prior.Id, Settings = approved.Settings with { Seed = prior.Settings.Seed } };
        var plan = script.Plan with { InputHash = SongClipMontageProtocol.InputHash(candidate, script.Analysis) };
        candidate = candidate with { ApprovedScript = script with { Plan = plan } };
        // The worker still verifies the original binding and every committed MP4.
        return JsonSerializer.Serialize(candidate) == JsonSerializer.Serialize(prior) ? prior : approved;
    }
}
