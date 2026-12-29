namespace AIHub.Services.SongClip;

internal static class LightVocalDisplay
{
    private const double Epsilon = .000001;

    internal static string Describe(LightProMaterials materials, SongClipLyricSource song,
        double start, double end, Func<string, string> l, bool compact = false)
    {
        var labels = new List<string>();
        static string Time(double seconds) =>
            TimeSpan.FromTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond)).ToString(@"mm\:ss\.ff");
        void Show(double from, double to, params string[] parts)
        {
            if (compact)
            {
                labels.AddRange(parts);
                return;
            }
            var first = Time(from);
            var last = Time(to);
            labels.Add((first == last ? first : first + "–" + last) + " " + string.Join(" + ", parts));
        }

        // The director needs every gap in the soundtrack. The display only needs
        // a warning where a lyric or an actual pending assignment is present.
        var marks = Marks(materials, song, start, end).OrderBy(x => x.Start).ToArray();
        (double From, double To)? pending = null;
        void Flush()
        {
            if (pending is { } last) Show(last.From, last.To, l("LightPro.Director.Unknown"));
            pending = null;
        }
        foreach (var span in LightDirector.Slice(materials, start, end))
        {
            var from = start + span.Start;
            var to = start + span.End;
            if (span.Confirmed)
            {
                Flush();
                if (span.Parts.Length == 0) Show(from, to, l("LightPro.Director.Pause"));
                else Show(from, to, span.Parts);
                continue;
            }

            // Merge overlapping evidence for the same missing assignment, keeping
            // separate phrases separate and never crossing a confirmed interval.
            foreach (var mark in marks)
            {
                if (mark.Start >= to - Epsilon) break;
                if (mark.Start < from - Epsilon && mark.End <= from + Epsilon) continue;
                var a = Math.Max(from, mark.Start);
                var b = Math.Min(to, mark.End);
                if (pending is { } prior)
                {
                    if (a <= prior.To + Epsilon)
                    {
                        pending = (prior.From, Math.Max(prior.To, b));
                        continue;
                    }
                    Show(prior.From, prior.To, l("LightPro.Director.Unknown"));
                }
                pending = (a, b);
            }
        }
        Flush();
        return labels.Count == 0 ? l("LightPro.Director.NoCues")
            : string.Join(" · ", compact ? labels.Distinct() : labels);
    }

    private static IEnumerable<(double Start, double End)> Marks(LightProMaterials materials,
        SongClipLyricSource song, double start, double end)
    {
        foreach (var span in materials.Spans)
            if (!span.Confirmed && span.Start < end && span.End > start)
                yield return (span.Start, span.End);
        foreach (var cue in song.Timings)
        {
            var at = cue.StartSeconds;
            var key = (long)Math.Round(at * 100, MidpointRounding.AwayFromZero);
            var until = cue.EndSeconds;
            if (materials.CueEnds.TryGetValue(key, out var verified))
            {
                // The assignment editor uses the rounded LRC start even when the
                // original performance has sub-centisecond precision.
                at = key / 100d;
                until ??= verified;
            }
            // A plain LRC timestamp is a point, not evidence of continuous singing.
            var stop = Math.Max(at, until ?? at);
            if (at < end && (at >= start || stop > start)) yield return (at, stop);
        }
    }
}
