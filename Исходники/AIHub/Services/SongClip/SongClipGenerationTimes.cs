using System.IO;
using AIHub.Models;

namespace AIHub.Services.SongClip;

// Called under the background controller lock. Keep only the measurements, not job inputs.
// Reuse the initial history read instead of loading every job again on each preview.
internal sealed class SongClipGenerationTimes
{
    private readonly Dictionary<(Guid Project, Guid Result), (DateTimeOffset Updated, double Seconds)> _times = [];

    internal void Load(IEnumerable<BackgroundOperationState> states)
    {
        _times.Clear();
        foreach (var state in states) Remember(state);
    }

    internal void Remember(BackgroundOperationState state)
    {
        if (state.Phase != BackgroundOperationPhase.Completed || state.Private ||
            state.Kind is not (SongClipAttempt.Kind or H3MusicRunner.Kind or InfiniteTalkRunner.Kind) ||
            state.GenerationHistory?.OutputPaths is not { Length: > 0 } paths ||
            !Guid.TryParseExact(state.Project, "N", out var project) || !Valid(state.ElapsedSeconds)) return;

        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path) || !path.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) continue;
            // Published files are results/<id>.mp4. Older projects used attempts/<id>/clip.mp4.
            var name = Path.GetFileNameWithoutExtension(path);
            if (name.Equals("clip", StringComparison.OrdinalIgnoreCase))
                name = Path.GetFileName(Path.GetDirectoryName(path));
            if (!Guid.TryParseExact(name, "N", out var result)) continue;
            var key = (project, result);
            if (!_times.TryGetValue(key, out var saved) || state.UpdatedUtc >= saved.Updated)
                _times[key] = (state.UpdatedUtc, state.ElapsedSeconds);
        }
    }

    internal double? Find(string projectId, string resultId) =>
        Guid.TryParseExact(projectId, "N", out var project) && Guid.TryParseExact(resultId, "N", out var result) &&
        _times.TryGetValue((project, result), out var entry) ? entry.Seconds : null;

    internal static bool Valid(double? seconds) => seconds is > 0 && seconds < TimeSpan.MaxValue.TotalSeconds;
}
