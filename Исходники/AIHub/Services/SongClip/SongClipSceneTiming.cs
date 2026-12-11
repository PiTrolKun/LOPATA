using System.IO;

namespace AIHub.Services.SongClip;

internal enum SongClipTimingEdge { Start, End }

internal sealed record SongClipTimingChange(SongClipMontageSlot[] Before, SongClipMontageSlot[] After,
    int[] ShiftedScenes, bool Limited)
{
    internal bool Changed => !ReferenceEquals(Before, After);
}

internal sealed record SongClipTimingRevision(SongClipMontageSlot[] Slots, int[] Unreviewed);
internal sealed record SongClipTimingHistory(SongClipTimingRevision Current, SongClipTimingRevision[] Previous);

internal static class SongClipSceneTiming
{
    private const double FrameTolerance = .00001;
    private const double MaxSeconds = 15.001;
    private readonly record struct FrameSpan(int Index, int Start, int End);

    internal static SongClipTimingChange Plan(SongClipMontageAnalysis analysis, SongClipMontageSlot[] slots,
        int scene, SongClipTimingEdge edge, double seconds)
    {
        if (scene < 1 || scene > slots.Length || !double.IsFinite(seconds)) throw Invalid();
        var frames = ReadFrames(analysis, slots);
        var total = SongFrames(analysis);
        var index = scene - 1;
        var old = edge == SongClipTimingEdge.Start ? frames[index].Start : frames[index].End;
        var rounded = Math.Round(seconds * analysis.Fps, MidpointRounding.AwayFromZero);
        if (Math.Abs(seconds - analysis.DurationSeconds) < .000001) rounded = total;
        var requested = (int)Math.Clamp(rounded, 0, total);
        var limited = requested != rounded;
        if (requested == old) return new(slots, slots, [], limited);
        if (scene == 1 && edge == SongClipTimingEdge.Start && old == 0
            || scene == slots.Length && edge == SongClipTimingEdge.End && old == total)
            return new(slots, slots, [], true);

        var right = requested > old;
        // Reflect leftward shifts so that both directions use the same gap and end-of-song rules.
        if (!right)
        {
            Array.Reverse(frames);
            for (var i = 0; i < frames.Length; i++) frames[i] = Reflect(frames[i], total);
            index = frames.Length - 1 - index;
        }
        var baseline = (FrameSpan[])frames.Clone();
        var remainder = Math.Abs(requested - old);
        var outward = right == (edge == SongClipTimingEdge.End);
        var maximumLength = (int)Math.Floor(MaxSeconds * analysis.Fps);
        var selected = frames[index];
        var shifted = new List<int>();
        int applied;
        if (!outward)
        {
            applied = Math.Min(remainder, selected.End - selected.Start - 1);
            // A trim gives the removed time to the neighbor at a shared cut.
            if (index > 0 && frames[index - 1].End == selected.Start)
            {
                var neighbor = frames[index - 1];
                applied = Math.Min(applied, Math.Max(0, maximumLength - (neighbor.End - neighbor.Start)));
                frames[index - 1] = neighbor with { End = neighbor.End + applied };
            }
            frames[index] = selected with { Start = selected.Start + applied };
        }
        else
        {
            var room = total - frames[^1].End;
            for (var i = index + 1; i < frames.Length; i++) room += frames[i].Start - frames[i - 1].End;
            if (index < frames.Length - 1) room += frames[^1].End - frames[^1].Start - 1;
            var maximumGrowth = Math.Max(0, maximumLength - (selected.End - selected.Start));
            applied = Math.Min(remainder, Math.Min(room, maximumGrowth));
            frames[index] = selected with { End = selected.End + applied };
            for (var i = index + 1; i < frames.Length; i++)
            {
                var span = frames[i];
                var overlap = frames[i - 1].End - span.Start;
                if (overlap <= 0) break;
                frames[i] = span with { Start = span.Start + overlap, End = i == frames.Length - 1
                    ? span.End + Math.Min(overlap, total - span.End) : span.End + overlap };
                shifted.Add(span.Index);
            }
        }
        if (applied == 0) return new(slots, slots, [], true);

        var result = (SongClipMontageSlot[])slots.Clone();
        for (var i = 0; i < frames.Length; i++)
        {
            if (frames[i] == baseline[i]) continue;
            var row = right ? frames[i] : Reflect(frames[i], total);
            var original = right ? baseline[i] : Reflect(baseline[i], total);
            var slot = slots[row.Index - 1];
            result[row.Index - 1] = slot with
            {
                StartSeconds = row.Start == original.Start ? slot.StartSeconds : row.Start / (double)analysis.Fps,
                EndSeconds = row.End == original.End ? slot.EndSeconds
                    : row.End == total ? analysis.DurationSeconds : row.End / (double)analysis.Fps
            };
        }
        return new(slots, result, shifted.ToArray(), limited || applied < remainder);
    }

    internal static SongClipMontageSlot[] MergePair(SongClipMontageAnalysis analysis, SongClipMontageSlot[] slots, int secondScene)
    {
        if (secondScene < 2 || secondScene > slots.Length) throw Invalid();
        var frames = ReadFrames(analysis, slots);
        var firstOffset = secondScene - 2;
        var first = slots[firstOffset];
        var second = slots[firstOffset + 1];
        if (frames[firstOffset].End != frames[firstOffset + 1].Start) throw Invalid();

        var startFrame = frames[firstOffset].Start;
        var length = frames[firstOffset + 1].End - startFrame;
        if (length <= (int)Math.Floor(MaxSeconds * analysis.Fps))
            return [.. slots.Take(firstOffset), first with { EndSeconds = second.EndSeconds },
                .. slots.Skip(secondScene).Select(slot => slot with { Index = slot.Index - 1 })];

        var cut = (startFrame + length / 2) / (double)analysis.Fps;
        var split = (SongClipMontageSlot[])slots.Clone();
        split[firstOffset] = first with { EndSeconds = cut };
        split[firstOffset + 1] = second with { StartSeconds = cut };
        return split;
    }

    internal static void Validate(SongClipMontageAnalysis analysis)
    {
        analysis.Validate();
        _ = ReadFrames(analysis, analysis.Slots);
    }

    internal static string[] Lines(SongClipLyricSource lyric, SongClipMontageSlot slot) => lyric.Timings
        .Where(cue => !cue.IsVocalEvent && (cue.EndSeconds is { } end && end > cue.StartSeconds
            ? cue.StartSeconds < slot.EndSeconds && end > slot.StartSeconds
            : cue.StartSeconds >= slot.StartSeconds - .000001 && cue.StartSeconds < slot.EndSeconds))
        .Select(cue => cue.Text).ToArray();

    private static FrameSpan[] ReadFrames(SongClipMontageAnalysis analysis, SongClipMontageSlot[] slots)
    {
        var total = SongFrames(analysis);
        var frames = new FrameSpan[slots.Length];
        var previousEnd = 0;
        for (var i = 0; i < slots.Length; i++)
        {
            var slot = slots[i];
            if (slot is null || slot.Index != i + 1 || slot.DurationSeconds > MaxSeconds + .000001) throw Invalid();
            var start = AtFrame(slot.StartSeconds, analysis.Fps);
            var end = Math.Abs(slot.EndSeconds - analysis.DurationSeconds) < .000001
                ? total : AtFrame(slot.EndSeconds, analysis.Fps);
            if (start < previousEnd || end <= start || end > total) throw Invalid();
            frames[i] = new(slot.Index, start, end);
            previousEnd = end;
        }
        return frames;
    }

    private static int SongFrames(SongClipMontageAnalysis analysis) => (int)Math.Ceiling(analysis.DurationSeconds * analysis.Fps - 1e-7);
    private static int AtFrame(double seconds, int fps)
    {
        var actual = seconds * fps;
        var frame = Math.Round(actual);
        if (!double.IsFinite(actual) || frame < 0 || frame > int.MaxValue || Math.Abs(actual - frame) > FrameTolerance)
            throw Invalid();
        return (int)frame;
    }

    private static FrameSpan Reflect(FrameSpan span, int total) => new(span.Index, total - span.End, total - span.Start);
    private static InvalidDataException Invalid() => new("SongClip.Screenwriter.TimingInvalid");
}
