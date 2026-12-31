using System.Text.RegularExpressions;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

// A batch of five music cells is only a window into the story. Exposing every
// beat of the story as a new instruction in every window restarts the plot.
internal sealed record LightPassage(int Number, int Cell, int Frame, string Text);
internal sealed record LightStoryClock(string Direction, LightPassage[] Passages)
{
    internal static string[] Sentences(string story) => Regex.Split(story.Trim(),
        @"(?<=[.!?…])\s+(?=[\p{Lu}«“""]|\d+\s)|\r?\n+", RegexOptions.CultureInvariant)
        .Select(p => p.Trim()).Where(p => p.Length != 0).ToArray();

    // A style answer may describe an action as an example. When the director
    // copies that example into the global reminder every page replays it,
    // overriding the approved placement. Keep the tone, not that extra action.
    internal string Reminder => string.Join(" ", Sentences(Direction).Select(phrase =>
    {
        if (!LightRoom.PositionAction(phrase)) return phrase;
        int split = phrase.IndexOfAny([':', '—']);
        return split > 0 && !LightRoom.PositionAction(phrase[..split]) ? phrase[..split].TrimEnd() : "";
    }).Where(p => p.Length != 0));

    internal object ForCell(double start, double end)
    {
        int first = Board.Snap(start), last = Board.Snap(end);
        var begins = Passages.Where(x => x.Frame >= first && x.Frame < last).ToArray();
        return new { performOnce = begins.Select(x => x.Text) };
    }

    // Only the links to the original instructions are inferred. Times come from
    // the real lyric intervals and required event placements. Unbound story
    // sentences share the available musical intervals between their anchors.
    internal static int[] Distribute(int cells, IReadOnlyList<int> anchors)
    {
        if (cells <= 0 || anchors.Any(n => n < 0 || n > cells)) throw new System.IO.InvalidDataException(SongClipMontageProtocol.InvalidReply);
        int[] positions = anchors.ToArray();
        int left = 0;
        while (left < positions.Length)
        {
            if (positions[left] > 0) { left++; continue; }
            int right = left;
            while (right < positions.Length && positions[right] == 0) right++;
            int start = left == 0 ? 1 : Math.Min(cells, positions[left - 1] + 1);
            int stop = right == positions.Length ? cells + 1 : positions[right];
            for (int i = left; i < right; i++)
            {
                double position = start + (double)Math.Max(0, stop - start) * (i - left) / (right - left);
                positions[i] = Math.Clamp((int)Math.Floor(position), 1, cells);
            }
            left = right;
        }
        return positions;
    }
}

internal sealed partial class LightDirector
{
    private sealed record LockedPoint(int Cell, string Instruction);
    private sealed record Progression(string Direction, Dictionary<string, int> Links);

    private const string DivideStory = """
        Build a running order, not a new story. Map EACH numbered sentence to a locked point only when
        BOTH describe the same particular occurrence. Use its number, not its cell. Zero for all other
        sentences, especially establishing views, ordinary walking, reactions and recurring motifs.
        An object in common, a person in common or a similar movement alone is NOT enough.
        The consequence and the action in adjacent sentences may share one point.
        Use an exact lyric or explicit author's decision instead of guessing from a visual resemblance.
        Direction is a short reminder in the story language of unchanging tone, camera, environment,
        character traits and constraints, NOT a synopsis. Never include a specific event or outcome,
        clothing changes, future locations, an ending or a chronology in direction.
        If toneAndStyle names events, summarize only the aesthetic, in a few words. Never copy a
        full answer or its examples into direction. It will be repeated throughout the entire clip.
        """;

    private async Task DivideStoryAsync(LightProduction state, Board.Cell[] cells, CancellationToken token)
    {
        if (state.StoryClock != null || state.Board != null || cells.Length <= 5 || state.Beats.Length > 0) return;
        var sentences = LightStoryClock.Sentences(draft.Story);
        if (sentences.Length < 2) return;
        var locks = new List<LockedPoint>();
        foreach (var c in state.Cues ?? [])
        {
            var cell = cells.Select((x, i) => (index: i + 1, overlap: Math.Min(x.End, c.End) - Math.Max(x.Start, c.Start)))
                .MaxBy(x => x.overlap);
            if (cell.overlap > 0) locks.Add(new(cell.index, c.Lyrics + " — " + c.Evidence));
        }
        foreach (var placement in state.Placements)
        {
            var e = Required.Single(x => x.Id == placement.EventId);
            locks.Add(new(placement.Cell, e.Action + " " + e.Result));
        }
        if (locks.Count == 0 && !draft.Resolutions.Any() && !Materials.Cards.Any(c => c.Wardrobe.Any())) return;

        report(.105, l("LightPro.Director.StoryTiming"));
        var entries = sentences.Select((text, i) => new { key = "p" + (i + 1), text }).ToArray();
        var links = Obj(entries.Select(e => (e.key, (object)Number(0, locks.Count))).ToArray());
        var (plan, _) = await Ask(DivideStory, Encode(new
        {
            draft.Intent, story = entries,
            toneAndStyle = draft.Decisions.Where(d => d.Topic == "style").Select(d => d.Answer),
            locked = locks.Select((x, i) => new { number = i + 1, x.Instruction })
        }), Obj(("direction", Text(2, 410)), ("links", links)), 400 + entries.Length * 16, LightRules.Staging, raw =>
        {
            var mapped = Read<Progression>(raw);
            if (string.IsNullOrWhiteSpace(mapped.Direction) || mapped.Links.Count != entries.Length ||
                entries.Any(e => !mapped.Links.TryGetValue(e.key, out var n) || n < 0 || n > locks.Count)) throw Invalid();
            return mapped;
        }, token);
        var anchors = entries.Select(e => plan.Links[e.key] == 0 ? 0 : locks[plan.Links[e.key] - 1].Cell).ToArray();
        var starts = LightStoryClock.Distribute(cells.Length, anchors);
        state.StoryClock = new(plan.Direction, entries.Select((p, i) => new LightPassage(
            i + 1, starts[i], Board.Snap(cells[starts[i] - 1].Start), p.text)).OrderBy(p => p.Cell).ToArray());
        save();
    }
}