using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal static class SongClipAttemptRetirement
{
    // A parked script draft has not started rendering. Do not feed its obsolete planning
    // contract to the new editor. A video job (including an approved script) is never matched.
    internal static bool LegacyPreparation(BackgroundOperationState state)
    {
        if (state.Kind != SongClipScreenwriter.Kind || state.Input.ValueKind != JsonValueKind.Object
            || !state.Input.TryGetProperty("Attempt", out var input)) return false;
        try
        {
            return input.Deserialize<SongClipAttempt>() is { NewDirection: false, Settings.Motion: not null } attempt
                && Guid.TryParseExact(attempt.Id, "N", out _) && Guid.TryParseExact(attempt.ProjectId, "N", out _)
                && attempt.ProjectId == state.Project && SongClipModes.IsDeno(attempt);
        }
        catch (JsonException) { return false; }
    }

    internal static SongClipAttempt? RetiredAttempt(BackgroundOperationState state)
    {
        if (state.Kind is not (SongClipAttempt.Kind or H3MusicRunner.Kind)) return null;
        try
        {
            var attempt = state.Input.Deserialize<SongClipAttempt>();
            return attempt is { Settings.Motion: not null } && attempt.ProjectId == state.Project
                && Guid.TryParseExact(attempt.Id, "N", out _) && Guid.TryParseExact(attempt.ProjectId, "N", out _)
                && IsRemoved(attempt.Model, attempt.Settings.Motion.Mode) ? attempt : null;
        }
        catch (JsonException) { return null; }
    }

    internal static void StopQueued(BackgroundOperationController controller, SongClipStore store)
    {
        foreach (var state in controller.PendingOperations)
        {
            if (controller.HasLiveOperation(state.Id)) continue;
            try
            {
                if (LegacyPreparation(state))
                {
                    controller.DiscardPending(state.Id);
                    continue;
                }
                if (RetiredAttempt(state) is not { } attempt) continue;
                controller.DiscardPending(state.Id);
                if (controller.PendingOperations.Any(pending => pending.Id == state.Id)) continue;
                var project = store.Load(attempt.ProjectId);
                if (project.PendingAttemptId != attempt.Id) continue;
                project.PendingAttemptId = "";
                store.Save(project);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
            {
                OwnedProcessRegistry.Log("song_clip_retired_attempt", "SongClip", detail: error.GetType().Name);
            }
        }
    }

    private static bool IsRemoved(string model, string? mode) =>
        model is "glitchframe" or H3MusicRunner.ModelId or GeekatplayRunner.ModelId
        && SongClipVariantCatalog.IsRetiredModel(model, mode);

    internal static void ClearRetiredCheckpoint(SongClipStore store, SongClipProject project)
    {
        if (project.PendingAttemptId.Length == 0) return;
        try
        {
            var snapshot = store.Resolve(project.Id, $"attempts/{project.PendingAttemptId}/snapshot.json");
            var attempt = JsonSerializer.Deserialize<SongClipAttempt>(File.ReadAllText(snapshot));
            if (attempt is not { Settings.Motion: not null } || attempt.Id != project.PendingAttemptId || attempt.ProjectId != project.Id
                || !IsRemoved(attempt.Model, attempt.Settings.Motion.Mode)) return;
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            if (!IsRemoved(project.Model, project.Settings.Motion.Mode)) return;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            OwnedProcessRegistry.Log("song_clip_retired_checkpoint", "SongClip", detail: error.GetType().Name);
            return;
        }
        var previous = project.PendingAttemptId;
        project.PendingAttemptId = "";
        try { store.Save(project); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            project.PendingAttemptId = previous;
            OwnedProcessRegistry.Log("song_clip_retired_checkpoint", "SongClip", detail: error.GetType().Name);
        }
    }
}
