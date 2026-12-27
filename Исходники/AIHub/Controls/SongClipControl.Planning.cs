using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private static SongClipProject FreshProject() => SongClipProject.CreateDraft();

    // Importing a different song creates a fresh project. Reimporting the same
    // song must keep its direction and any immutable attempt awaiting continuation.
    internal void AdoptImportedSong(SongClipProject imported)
    {
        if (imported.Id != _project.Id) imported.Settings = imported.Settings with { Prompt = "" };
        _store.Save(imported);
        SongClipAttemptRetirement.ClearRetiredCheckpoint(_store, imported);
        _project = imported;
    }

    // Planning is enabled only for new work. Returning the saved object intact
    // preserves legacy request identity and its committed model checkpoints.
    internal SongClipAttempt SelectStartAttempt(SongClipAttempt? restored = null, bool fresh = false)
    {
        if (restored is not null) return restored;
        if (!fresh && _project.PendingAttemptId.Length > 0)
        {
            var previous = JsonSerializer.Deserialize<SongClipAttempt>(File.ReadAllText(
                _store.Resolve(_project.Id, "attempts/" + _project.PendingAttemptId + "/snapshot.json")));
            var comparable = _project.Settings;
            if (previous?.Settings.Deno?.LipSync == SongClipLipSync.Gentle && comparable.Deno is { LipSync: null } deno)
                comparable = comparable with { Deno = deno with { LipSync = SongClipLipSync.Gentle } };
            if (previous is { ApprovedScript: null } && !SongClipVariantCatalog.IsRetired(previous)
                && previous.Model == _project.Model
                // Pre-planner pending renders have no script to upgrade. Keep them resumable
                // by their exact historical identity, never as input for a fresh launch.
                && (previous.NewDirection == IsNewDirection ||
                    previous is { NewDirection: false, PlanningVersion: 0 } && _project.NewDirection != true)
                && previous.Song == _project.Song && previous.Reference == _project.Reference
                && previous.Name == _project.Name && previous.Lyrics == _project.Lyrics
                && previous.Timings == _project.Timings
                && SongClipReferences.Same(previous.References, _project.References)
                && previous.Settings with { Seed = comparable.Seed } == comparable)
                return previous;
        }
        // Canonicalize only new work. Old matching null-reference snapshots above
        // must remain byte-for-byte legacy inputs on continuation.
        _syncingSizes = true;
        try
        {
            if (_motionSize.SelectedItem is FrameSize motion) SelectGenerationSize(_motionSize, motion);
            if (_geekSize.SelectedItem is FrameSize geek) SelectGenerationSize(_geekSize, geek);
            CaptureMotionSettings();
        }
        finally { _syncingSizes = false; }
        var references = SongClipReferences.For(_project).ToArray();
        _project.References = references; _project.Reference = references.FirstOrDefault()?.File ?? "";
        if (_project.Settings.Motion.Mode == SongClipModes.Montage && _project.Settings.Montage is null)
            _project.Settings = _project.Settings with { Montage = new SongClipMontageSettings() };
        var settings = _project.Settings with { Seed = _project.Settings.Seed < 0
            ? Random.Shared.NextInt64(0, int.MaxValue) : _project.Settings.Seed };
        if (IsDeno && settings.Deno?.LipSync is null)
            settings.Deno = (settings.Deno ?? new()) with { LipSync = SongClipLipSync.Gentle };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), _project.Id,
            _project.Song, _project.Reference, _project.Name, _project.Lyrics, _project.Timings,
            settings, _root, _connections)
        {
            Model = _project.Model, PlanningVersion = 1, TimingVersion = 1,
            NewDirection = IsNewDirection, References = references.ToArray(),
            AutomaticGemma = IsNewDirection && _project.ScreenwriterModel is null,
            MaintenanceComfy = _project.Model == H3MusicRunner.ModelId && AIHub.Services.VideoPreparation.VideoH3RuntimeCatalog.UsesMaintenanceComfy
        };
        return SongClipDeno.ForNewAttempt(attempt);
    }
}
