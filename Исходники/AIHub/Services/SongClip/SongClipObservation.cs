namespace AIHub.Services.SongClip;

// A worker can complete several steps in one UI tick. Publish into a single
// compressed list, then let both views sample its tail at their own pace.
internal sealed class SongClipFrameHistory
{
    private readonly List<SongClipPreviewFrame> _frames = [];
    private readonly HashSet<(Guid Run, SongClipPreviewKind Kind, int Scene, int Pass, int Step)> _seen = [];
    private readonly Dictionary<(SongClipPreviewKind Kind, int Scene, int Pass, int Step), int> _revisions = [];
    private readonly object _gate = new();
    private object? _session;
    internal string? ProjectId { get; private set; }
    internal string? AttemptId { get; private set; }
    internal int Count { get { lock (_gate) return _frames.Count; } }
    internal SongClipPreviewFrame this[int index] { get { lock (_gate) return _frames[index]; } }

    internal Action<SongClipPreviewFrame> Begin(string project, string attempt)
    {
        var session = new object();
        lock (_gate)
        {
            if (ProjectId != project || AttemptId != attempt) Clear();
            ProjectId = project;
            AttemptId = attempt;
            _session = session;
        }
        return frame =>
        {
            lock (_gate)
            {
                if (_session != session || !_seen.Add((frame.RunId, frame.Kind, frame.Scene, frame.Pass, frame.Step))) return;
                var key = (frame.Kind, frame.Scene, frame.Pass, frame.Step);
                var revision = _revisions.GetValueOrDefault(key) + 1;
                _revisions[key] = revision;
                _frames.Add(revision == 1 ? frame : frame with { Revision = revision });
            }
        };
    }

    internal void End()
    {
        lock (_gate)
        {
            _session = null;
            _seen.Clear();
        }
    }

    internal void Clear()
    {
        lock (_gate)
        {
            End();
            _frames.Clear();
            _revisions.Clear();
            ProjectId = AttemptId = null;
        }
    }
}

internal sealed record SongClipTimingHighlight(int[] Active, int[] Past, int? Before, int? After, string Lyrics)
{
    internal static readonly SongClipTimingHighlight Empty = new([], [], null, null, "");
    internal int? Target => Active.Length > 0 ? Active[0] : Before ?? After;
}

internal sealed class SongClipObservationTiming
{
    private sealed record Cue(int Row, double Start, double? End, string Text);
    private readonly Cue[] _cues;
    private readonly bool _partial;
    internal string[] Rows { get; }
    internal bool HasCues => _cues.Length > 0;

    internal SongClipObservationTiming(SongClipAttempt attempt)
    {
        Rows = attempt.Timings.Replace("\r", "").Split('\n');
        _partial = attempt.PartialLyricTiming;
        var cues = new List<Cue>();
        // Metadata in the original file has finer precision than the displayed LRC.
        // Match centiseconds in performance order, never by the words of a chorus.
        var confirmed = attempt.ConfirmedTiming?.Where(x => x.IsConfirmed && x.StartSeconds.HasValue)
            .GroupBy(x => Math.Round(x.StartSeconds!.Value * 100, MidpointRounding.AwayFromZero))
            .ToDictionary(g => g.Key, g => new Queue<AIHub.Models.MusicPerformedLine>(g));
        var parsed = new List<SongClipLyricCue>();
        for (var row = 0; row < Rows.Length; row++)
        {
            parsed.Clear();
            SongClipVisualProtocol.ReadTimingRow(Rows[row], parsed);
            foreach (var cue in parsed)
            {
                if (confirmed is null) cues.Add(new(row, cue.StartSeconds, null, cue.Text));
                else if (confirmed.TryGetValue(Math.Round(cue.StartSeconds * 100, MidpointRounding.AwayFromZero), out var matches)
                    && matches.TryDequeue(out var line))
                {
                    if (line.IsSpoken) cues.Add(new(row, line.StartSeconds!.Value, line.EndSeconds, line.Text));
                }
                else _partial = true;
            }
        }
        if (confirmed?.Values.Any(q => q.Any(x => x.IsSpoken)) == true) _partial = true;
        _cues = cues.OrderBy(x => x.Start).ToArray();
    }

    internal SongClipTimingHighlight At(SongClipMontageSlot? slot)
    {
        if (slot is null || slot.EndSeconds <= slot.StartSeconds || _cues.Length == 0) return SongClipTimingHighlight.Empty;
        var active = _cues.Where(c => c.Start < slot.EndSeconds &&
            (c.End > c.Start ? c.End > slot.StartSeconds : c.Start >= slot.StartSeconds - .000001)).ToArray();
        var past = _cues.Where(c => c.Start < slot.StartSeconds).Select(c => c.Row)
            .Except(_cues.Where(c => c.Start >= slot.StartSeconds).Select(c => c.Row)).ToArray();
        if (active.Length > 0)
            return new(active.Select(c => c.Row).Distinct().ToArray(), past, null, null,
                string.Join("\n", active.DistinctBy(c => c.Row).Select(c => c.Text)));

        // Start-only LRC does not tell us when a previous phrase stopped.
        var previous = _cues.LastOrDefault(c => c.Start < slot.StartSeconds);
        var next = _cues.FirstOrDefault(c => c.Start >= slot.EndSeconds);
        if (_partial || previous is not null && !(previous.End > previous.Start)) return new([], past, null, null, "");
        return new([], past, next?.Row, next is null ? previous?.Row : null, "");
    }
}
