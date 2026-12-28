using System.IO;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed record SongClipScoreDelta(string Entity, string Property, string Value)
{
    internal (string, string) Key => (Entity.Trim().ToLowerInvariant(), Property.Trim().ToLowerInvariant());
}

// Source is the one-based board note. AtFrame is the first absolute frame with the new state.
internal sealed record SongClipScoreFact(string Entity, string Property, string Value, int Source, int AtFrame)
{
    // Exact outcome of this move, not the ending of the containing note.
    [System.Text.Json.Serialization.JsonIgnore] public string Outcome { get; init; } = "";
}
internal sealed record SongClipScoreOutcome(string Result, int Source, int AtFrame);
internal sealed record SongClipScorePhase(int Frame, string Action, string Result, int Source, bool Continuation, bool Completes)
{
    public SongClipScoreDelta[] Changes { get; init; } = [];
    // The change itself must remain private to the later shot. Only signal that this
    // cut interrupts a change to a pictured subject, not a held view or camera cue.
    [System.Text.Json.Serialization.JsonIgnore] public bool PendingPictureChange { get; init; }
}

internal sealed record SongClipScoreContext(SongClipScoreFact[] State, SongClipScorePhase[] Phases)
{
    public SongClipScoreOutcome? Prior { get; init; }
}

internal static class SongClipScoreMemory
{
    internal static bool Enabled(Board.Prepared board) => board.Entries.Any(e => e.Note.Result is not null);

    // At page boundaries the cut grid isn't known yet. Fold only the completed, accepted notes.
    internal static SongClipScoreDelta[] Current(IEnumerable<Board.Note> notes)
    {
        var state = new Dictionary<(string, string), SongClipScoreDelta>();
        foreach (var note in notes)
        {
            foreach (var change in note.Changes ?? []) state[change.Key] = change;
            foreach (var step in note.Then ?? [])
                foreach (var change in step.Changes) state[change.Key] = change;
        }
        return state.Values.ToArray();
    }

    // Rebuild from absolute note times, never old shot indices. The same rule covers merged/moved cuts and retries.
    internal static SongClipScoreContext For(Board.Prepared board, SongClipMontageSlot slot)
    {
        int total = Board.TotalFrames(board.Analysis);
        int begin = Board.Snap(slot.StartSeconds);
        int end = Math.Abs(slot.EndSeconds - board.Analysis.DurationSeconds) < .000001 ? total : Board.Snap(slot.EndSeconds);
        var state = new Dictionary<(string, string), SongClipScoreFact>();
        var phases = new List<SongClipScorePhase>();
        SongClipScoreOutcome? prior = null;
        var entries = board.Entries;
        for (var i = 0; i < entries.Length && entries[i].StartFrame < end; i++)
        {
            var (start, _, note) = entries[i];
            int stop = i + 1 < entries.Length ? entries[i + 1].StartFrame : total;
            var steps = note.Then ?? [];
            var from = start;
            for (int j = 0; j <= steps.Length && from < end; j++)
            {
                // Reserve at least one frame per move, even for adjacent percentages.
                int to = j == steps.Length ? stop : Math.Clamp(
                    start + ((stop - start) * steps[j].Percent + 50) / 100, from + 1, stop - (steps.Length - j));
                var action = j == 0 ? note.Moment : steps[j - 1].Action;
                var result = j == 0 ? note.Result ?? "" : steps[j - 1].Result;
                var changes = j == 0 ? note.Changes ?? [] : steps[j - 1].Changes;
                if (to <= begin)
                {
                    if (result.Length > 0) prior = new(result, i + 1, to);
                    foreach (var change in changes)
                        state[change.Key] = new(change.Entity, change.Property, change.Value, i + 1, to) { Outcome = result };
                }
                else
                {
                    // A technical cut can interrupt a move. Its outcome belongs only to the shot that finishes it.
                    bool completes = to <= end;
                    phases.Add(new(Math.Max(0, from - begin), action, completes ? result : "", i + 1, from < begin, completes)
                    {
                        Changes = completes ? changes : [],
                        PendingPictureChange = !completes && changes.Any(change =>
                            change.Entity.Trim().StartsWith("ref", StringComparison.OrdinalIgnoreCase)
                            && int.TryParse(change.Entity.Trim().AsSpan(3), out int picture) && picture > 0)
                    });
                }
                from = to;
            }
        }
        if (phases.Count == 0 || phases[0].Frame != 0) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        return new(state.Values.ToArray(), phases.ToArray()) { Prior = prior };
    }
}
