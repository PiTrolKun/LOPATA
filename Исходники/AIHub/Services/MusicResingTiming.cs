using AIHub.Models;

namespace AIHub.Services;

internal static class MusicResingTiming
{
    internal static async Task PreserveOutsideAsync(MusicGenerationJobs jobs, MusicGenerationJob source, int sourceIndex,
        MusicGenerationJob result, MusicResingSpan span, CancellationToken token)
    {
        var store = new MusicLyricsTimingStore(jobs);
        var original = await store.ReadForEditingAsync(source, sourceIndex, token);
        if (original is null) return;
        var current = await store.ReadForEditingAsync(result, 0, token);
        // A Flash continuation can run past the old end. There is no old suffix to transfer.
        var tail = result.Resing?.RecreateTail == true;
        var lyrics = MusicTimedLyrics.Normalize(result.Lyrics);
        var (prefix, suffix) = Edges(original.SourceLyrics, lyrics);
        var changeEnd = original.SourceLyrics.Length - suffix;
        var delta = lyrics.Length - original.SourceLyrics.Length;

        var preserved = new List<MusicTimedLyricsLine>();
        foreach (var line in original.Lines)
        {
            if (!Outside(line.StartSeconds, line.EndSeconds)) continue;
            var position = line.SourceStart;
            if (line.SourceStart + line.SourceLength > prefix)
            {
                if (line.SourceStart < changeEnd) continue;
                position += delta;
            }
            var shift = position - line.SourceStart;
            preserved.Add(line with
            {
                SourceStart = position,
                Words = line.Words.Select(word => word with { SourceStart = word.SourceStart + shift }).ToArray()
            });
        }
        if (preserved.Count == 0) return;

        foreach (var line in current?.Lines ?? [])
            if (preserved.All(old => old.SourceStart + old.SourceLength <= line.SourceStart && old.EndSeconds <= line.StartSeconds
                || line.SourceStart + line.SourceLength <= old.SourceStart && line.EndSeconds <= old.StartSeconds))
                preserved.Add(line);

        var monotonic = preserved.OrderBy(line => line.SourceStart).ToArray();
        var performance = original.Performance?.Entries.Where(line =>
            line.IsConfirmed && line.StartSeconds is { } start && line.EndSeconds is { } end && Outside(start, end)).ToList() ?? [];
        foreach (var line in current?.Performance?.Entries ?? [])
            if (line.StartSeconds is { } start && line.EndSeconds is { } end && !Outside(start, end)
                && !performance.Any(old => old.StartSeconds is { } oldStart && old.EndSeconds is { } oldEnd && Overlap(oldStart, oldEnd, start, end)))
                performance.Add(line);

        var audioPath = result.Variants[0].ResultPath;
        var timing = new MusicTimedLyrics
        {
            JobId = result.Id,
            Variant = 0,
            ProjectId = result.ProjectId,
            ProjectStep = result.ProjectStep,
            SourceLyrics = lyrics,
            LyricsHash = MusicTimedLyrics.HashLyrics(lyrics),
            AudioPayloadHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(audioPath, token),
            DurationSeconds = result.Variants[0].DurationSeconds!.Value,
            Provider = current?.Provider ?? original.Provider,
            ProviderVersion = current?.ProviderVersion ?? original.ProviderVersion,
            Accuracy = monotonic.Any(line => line.Words.Length > 0) ? "word" : "line",
            Lines = monotonic,
            Performance = performance.Count > 0 ? new(performance.OrderBy(line => line.StartSeconds).ToArray()) : null
        };
        timing.Validate();
        await store.PublishAsync(result.Id, 0, timing, token);
        jobs.SetKaraokeReadiness(result.Id, 0, MusicKaraokeReadiness.Ready);

        bool Outside(double start, double end) => end <= span.Start || !tail && start >= span.End;
    }

    private static bool Overlap(double a, double b, double c, double d) => a < d && c < b;

    private static (int Prefix, int Suffix) Edges(string original, string edited)
    {
        var common = Math.Min(original.Length, edited.Length);
        var prefix = 0;
        while (prefix < common && original[prefix] == edited[prefix]) prefix++;
        var suffix = 0;
        while (suffix < common - prefix && original[^(suffix + 1)] == edited[^(suffix + 1)]) suffix++;
        return (prefix, suffix);
    }
}
