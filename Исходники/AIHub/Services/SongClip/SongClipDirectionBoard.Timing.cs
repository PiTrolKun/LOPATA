using System.Globalization;

namespace AIHub.Services.SongClip;

internal static partial class SongClipDirectionBoard
{
    // Match the native montage clock, including its fractional final frame.
    private const int Fps = 24, Min = 2 * Fps, Max = 15 * Fps;
    private const double Epsilon = 1e-7, InstrumentalGap = 4.5;
    internal static int TotalFrames(SongClipMontageAnalysis source) => (int)Math.Ceiling(source.DurationSeconds * Fps - Epsilon);
    private static int Floor(double time) => (int)Math.Floor(time * Fps + Epsilon);
    internal static int Snap(double time) => (int)Math.Round(time * Fps, MidpointRounding.AwayFromZero);
    private static int LastMinimum(SongClipMontageAnalysis source) => Min + (TotalFrames(source) > source.DurationSeconds * Fps + Epsilon ? 1 : 0);

    internal sealed record Cell(string Id, double Start, double End, string[] Lyrics, string Voice);

    internal static Cell[] Cells(SongClipMontageAnalysis analysis, SongClipLyricSource source)
        => TimelineCells(analysis, source, []);

    internal static Cell[] TimelineCells(SongClipMontageAnalysis analysis, SongClipLyricSource source,
        IEnumerable<double> explicitCues)
    {
        int total = TotalFrames(analysis);
        if (total < 1) throw Mismatch();
        var times = source.Timings.Where(t => t.StartSeconds >= 0 && t.StartSeconds < analysis.DurationSeconds)
            .OrderBy(t => t.StartSeconds).ToArray();
        var origins = new SortedSet<int> { 0, total };
        if (times.Length == 0)
            foreach (var slot in analysis.Slots) origins.Add(Snap(slot.StartSeconds));
        double? priorEnd = 0;
        foreach (var cue in times)
        {
            if (priorEnd is { } stop && cue.StartSeconds - stop > InstrumentalGap) origins.Add((int)Math.Ceiling(stop * Fps - Epsilon));
            origins.Add(Floor(cue.StartSeconds));
            priorEnd = cue.EndSeconds is { } end ? Math.Max(priorEnd ?? 0, end) : null;
        }
        if (priorEnd is { } last && analysis.DurationSeconds - last > InstrumentalGap) origins.Add((int)Math.Ceiling(last * Fps - Epsilon));
        // Give an explicit event boundary priority over a nearby tentative lyric cut. Very short
        // cues remain inside a legal shot and are expressed as local offsets by the director.
        var fixedFrames = explicitCues.Where(x => x > 0 && x < analysis.DurationSeconds)
            .Select(Snap).Distinct().Order().ToArray();
        int previous = 0;
        foreach (var frame in fixedFrames)
        {
            if (frame - previous < Min || total - frame < LastMinimum(analysis)) continue;
            origins.GetViewBetween(frame - Min + 1, frame + Min - 1).Clear();
            origins.Add(frame);
            previous = frame;
        }
        var edges = new List<int> { 0 };
        foreach (var frame in origins)
        {
            if (frame != total && (frame - edges[^1] < Min || total - frame < LastMinimum(analysis))) continue;
            // Do not ask the model to invent extra lyrics for long solos or a sustained phrase.
            int start = edges[^1], parts = 1 + (frame - start - 1) / Max;
            for (var k = 1; k < parts; k++) edges.Add(start + (int)((long)(frame - start) * k / parts));
            edges.Add(frame);
        }
        var result = new Cell[edges.Count - 1];
        var cursor = 0;
        for (var i = 0; i < result.Length; i++)
        {
            var a = edges[i] / (double)Fps;
            var b = edges[i + 1] == total ? analysis.DurationSeconds : edges[i + 1] / (double)Fps;
            int first = cursor;
            while (cursor < times.Length && times[cursor].StartSeconds < b) cursor++;
            var words = times[first..cursor].Where(cue => !cue.IsVocalEvent).Select(cue => cue.Text).ToArray();
            var song = SongClipVocalDirection.For(source, new(i + 1, a, b));
            var voice = song.Instrumental ? "instrumental" : first < cursor ? "cue" :
                first == 0 || source.PartialLyricTiming || times[first - 1].EndSeconds is null ? "unknown" : "carry";
            result[i] = new("b" + (i + 1).ToString("D3", CultureInfo.InvariantCulture), a, b, words, voice);
        }
        return result;
    }

    private static Prepared Schedule(SongClipAttempt attempt, SongClipMontageAnalysis analysis, SongClipLyricSource source,
        Cell[] cells, Note[] notes, OutputModelUse model, CancellationToken token)
        => ScheduleClock(attempt, analysis, source, cells, notes, model, token, null);

    // lightPRO can lock a cast or a timed event to an exact cue. A change of pictures requires
    // a real cut, even in the same medium. Other workflows retain the original musical margins.
    internal static Prepared ScheduleClock(SongClipAttempt attempt, SongClipMontageAnalysis analysis, SongClipLyricSource source,
        Cell[] cells, Note[] notes, OutputModelUse model, CancellationToken token, bool[]? fixedCuts,
        IReadOnlySet<int>? wholeCellStarts = null)
    {
        var clock = new Clock(attempt, analysis, source);
        var starts = cells.Select(c => Snap(c.Start)).ToArray();
        var pins = new List<int> { 0 };
        for (int i = 1; i < starts.Length; i++)
        {
            var note = notes[i];
            var prior = notes[i - 1];
            if (fixedCuts?[i] == true || wholeCellStarts?.Contains(starts[i]) == true ||
                wholeCellStarts?.Contains(starts[i - 1]) == true)
            {
                pins.Add(starts[i]);
                continue;
            }
            if (SameWorld(note, prior)) continue;
            int at = starts[i], next = i + 1 < starts.Length ? starts[i + 1] : clock.Total;
            int margin = Math.Min(27, Math.Min(at - starts[i - 1], next - at) / 3);
            // Leave room for the next mandatory change, even if it is only two seconds away.
            int lo = Math.Max(at - margin, pins[^1] + Min);
            int hi = Math.Min(at + margin, next - (next == clock.Total ? clock.LastMin : Min));
            var pick = clock.Near(lo, hi).Append(at)
                .MinBy(x => (clock.ChangeCost(x) + .067 * Math.Abs(x - at), Math.Abs(x - at), x));
            pins.Add(pick);
            starts[i] = pick;
        }
        pins.Add(clock.Total);
        int[] cuts = clock.Solve(pins, starts, notes, token, wholeCellStarts);
        var slots = new SongClipMontageSlot[cuts.Length - 1];
        for (int i = 0; i < slots.Length; i++)
            slots[i] = new(i + 1, cuts[i] / (double)Fps, i + 1 == slots.Length ? analysis.DurationSeconds : cuts[i + 1] / (double)Fps);

        // A musical note belongs to one shot only. Don't squeeze a new action into its last few frames.
        var entries = new Entry[notes.Length];
        for (int i = 0; i < starts.Length; i++)
        {
            int frame = starts[i], slot = LowerBound(cuts, frame + 1);
            int next = i + 1 < starts.Length ? starts[i + 1] : clock.Total;
            if (slot < slots.Length && cuts[slot] - frame <= Math.Min(17, (next - frame) / 3))
                frame = cuts[slot++];
            entries[i] = new(frame, slot, notes[i]);
        }
        return new(analysis with { Slots = slots }, model, entries);
    }

    private static bool SameWorld(Note x, Note y) => x.Plane == y.Plane &&
        string.Equals(x.Medium.Trim(), y.Medium.Trim(), StringComparison.OrdinalIgnoreCase);

    private static int LowerBound(int[] sorted, int key)
    {
        int index = Array.BinarySearch(sorted, key);
        return index < 0 ? ~index : index;
    }

    /// <summary>Two short-range passes on the frame grid. No sample rate conversion or lyric rewriting.</summary>
    private sealed class Clock
    {
        private const double TurnWeight = 3.1;
        internal readonly int Total;
        internal readonly int LastMin;
        private readonly int _vocalEntry = -1;
        private readonly int[] _beats;
        private readonly int[] _original;
        private readonly SortedSet<int> _points = [];
        private readonly HashSet<int> _words = [], _long = [], _lines = [];
        private readonly Dictionary<int, double> _margins = [];

        internal Clock(SongClipAttempt attempt, SongClipMontageAnalysis analysis, SongClipLyricSource source)
        {
            Total = TotalFrames(analysis);
            LastMin = LastMinimum(analysis);
            _beats = analysis.BeatTimes.Select(Snap).Distinct().ToArray();
            _original = analysis.Slots.Select(s => Snap(s.StartSeconds)).Append(Total).Distinct().ToArray();
            _points.UnionWith(_beats);
            _points.UnionWith(_original);
            // A half-second fallback guarantees a path across beatless music.
            for (long x = 0; x < Total; x += Fps / 2) _points.Add((int)x);
            foreach (var cue in source.Timings)
            {
                if (cue.StartSeconds >= 0 && cue.StartSeconds < analysis.DurationSeconds) _points.Add(Floor(cue.StartSeconds));
                Mark(cue.StartSeconds, cue.EndSeconds, false);
            }
            foreach (var line in attempt.ConfirmedTiming ?? [])
                if (line.IsConfirmed)
                    foreach (var word in line.Words) Mark(word.StartSeconds, word.EndSeconds, true);
            // Only a complete, verified track establishes a silent introduction. Choose
            // the frame immediately before onset so no part of the first word is cut.
            if (attempt.ConfirmedTiming is not null && !source.PartialLyricTiming
                && source.Timings.MinBy(cue => cue.StartSeconds) is { StartSeconds: > InstrumentalGap, EndSeconds: { } end } first
                && first.StartSeconds < analysis.DurationSeconds && end > first.StartSeconds
                && !_words.Contains(Floor(first.StartSeconds)))
                _vocalEntry = Floor(first.StartSeconds);
        }

        private void Mark(double? from, double? to, bool word)
        {
            if (from is not { } a || to is not { } b || a < 0 || b <= a || !double.IsFinite(b) || a * Fps >= Total) return;
            int start = Floor(a), end = (int)Math.Min(Total, Math.Ceiling(b * Fps - Epsilon));
            for (int i = start + 1; i < end; i++)
            {
                if (!word) _lines.Add(i);
                else
                {
                    _words.Add(i);
                    if (b - a >= 1.2 - Epsilon) _long.Add(i);
                }
            }
            foreach (var x in new[] { start, end, start - 3, end + 3 }) if (x > 0 && x < Total) _points.Add(x);
            for (int i = 0; i < 5; i++)
            {
                var toll = (5 - i) * .23;
                _margins[start - i] = _margins.GetValueOrDefault(start - i) + toll;
                _margins[end + i] = _margins.GetValueOrDefault(end + i) + toll;
            }
        }

        internal IEnumerable<int> Near(int lo, int hi) => _points.GetViewBetween(lo, hi);
        private static int Distance(int x, int[] values)
        {
            var pos = LowerBound(values, x);
            return Math.Min(pos == 0 ? 999 : x - values[pos - 1], pos == values.Length ? 999 : values[pos] - x);
        }
        private double Risk(int x) => .60 * new[] { -3, -1, 1, 3 }.Count(d => _words.Contains(x + d));
        private double Band(int x) => (_words.Contains(x) ? 7 : 0) + (_long.Contains(x) ? 6 : 0) + (_lines.Contains(x) ? 4 : 0)
            + _margins.GetValueOrDefault(x) + .15 * Math.Min(9, Distance(x, _beats));

        internal double ChangeCost(int x) => x == _vocalEntry ? 0 : Risk(x) + .23 * Band(x) + Math.Min(3.2, .52 * Distance(x, _beats))
            + (_words.Contains(x) ? 3.25 : _lines.Contains(x) ? .62 : 0) + (Distance(x, _original) == 0 ? 0 : .41);

        internal int[] Solve(List<int> pins, int[] starts, Note[] notes, CancellationToken token,
            IReadOnlySet<int>? wholeCellStarts)
        {
            if (Total <= LastMin) return [0, Total];
            _points.UnionWith(starts);
            var turns = starts.Where((_, i) => notes[i].Link == "turn").ToArray();
            var cut = Pass(_original, false);
            return Pass(cut, true);

            int[] Pass(int[] prior, bool balance)
            {
                var cuts = new List<int> { 0 };
                foreach (var (left, right) in pins.Zip(pins.Skip(1)))
                {
                    token.ThrowIfCancellationRequested();
                    // Both edges of a one-off action are pinned. A cut inside it would tell
                    // two shots to perform the same gesture or separate it from its outcome.
                    if (right - left <= Max && wholeCellStarts?.Contains(left) == true)
                    {
                        cuts.Add(right);
                        continue;
                    }
                    var points = Near(left, right).ToArray();
                    var cost = new double[points.Length];
                    var previous = new int[points.Length];
                    for (int j = 1; j < points.Length; j++)
                    {
                        if ((j & 255) == 0) token.ThrowIfCancellationRequested();
                        int end = points[j], minimum = end == Total ? LastMin : Min;
                        cost[j] = double.PositiveInfinity;
                        double fee = end == right ? 0 : CutCost(end, prior, balance, turns, starts, notes);
                        for (int i = j - 1; i >= 0 && end - points[i] <= Max; i--)
                        {
                            int begin = points[i];
                            if (end - begin < minimum || !double.IsFinite(cost[i])) continue;
                            int omitted = LowerBound(prior, end) - LowerBound(prior, begin + 1);
                            int missed = Math.Max(0, LowerBound(turns, end - 18) - LowerBound(turns, begin + 19));
                            double seconds = (end - begin) / (double)Fps;
                            int pace = notes[LowerBound(starts, begin + (end - begin) / 2 + 1) - 1].Pace;
                            double drift = (seconds - pace) / Math.Max(1.7, (balance ? .43 : .39) * pace);
                            double lengthFee = Math.Min(balance ? 9 : 7, (balance ? .88 : .85) * drift * drift)
                                + (balance ? 2.1 : .58) * Math.Pow(Math.Max(0, seconds - 14), 2);
                            double value = cost[i] + fee + lengthFee + (balance ? .41 : .90) * omitted + (balance ? 1.9 : TurnWeight) * missed;
                            if (balance)
                            {
                                int last = LowerBound(starts, end), actions = last - LowerBound(starts, begin);
                                if (actions == 0) value += .92;
                                if (actions > 2) value += 2.8 * (actions - 2) * (actions - 2);
                                if (actions > 0 && starts[last - 1] > end - 22) value += 2;
                            }
                            if (value >= cost[j]) continue;
                            cost[j] = value;
                            previous[j] = i;
                        }
                    }
                    if (!double.IsFinite(cost[^1])) throw Mismatch();
                    var trail = new Stack<int>();
                    for (int i = points.Length - 1; i > 0; i = previous[i]) trail.Push(points[i]);
                    cuts.AddRange(trail);
                }
                return cuts.ToArray();
            }
        }

        private double CutCost(int x, int[] prior, bool balance, int[] turns, int[] starts, Note[] notes)
        {
            // Give the first entrance the weight of a dramatic turn without forcing a cut
            // across a shorter shot or adding that incentive to later vocal phrases.
            if (x == _vocalEntry) return -TurnWeight;
            bool old = Distance(x, prior) == 0;
            if (balance) return Risk(x) + .32 * Band(x) + (_words.Contains(x) ? 2.4 : 0)
                + Math.Min(2.4, .51 * Distance(x, _beats)) + (old ? 0 : 1.3);
            var plane = notes[LowerBound(starts, x + 1) - 1].Plane;
            var weight = plane is "detail" or "portrayed" || Distance(x, turns) < 12 ? .22 : .74;
            return weight * Band(x) + (old ? .3 : 1.70) + (_long.Contains(x) ? 2.2 : 0);
        }
    }
}
