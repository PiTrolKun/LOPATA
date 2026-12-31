using System.Text.RegularExpressions;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // Review the applicable parts of an older instruction. Never modify the saved
    // answer or delete a camera direction just because a later answer changed the fit.
    private const string CheckEarlierMove = """
        An earlier instruction may mention a garment moving. A LATER accepted answer fixes
        a specific movement to a DIFFERENT lyric. Which words of the earlier instruction
        ask for that same change in fit here and are therefore superseded? Compare the
        item and the wearer. For the same garment and motion only, give the number of the
        later answer, and first and last word numbers (inclusive) of ONLY the obsolete
        movement with the relevant clothing noun. Use the given word numbers, even for
        a truncated ending. Never include a camera instruction, interaction, body pose,
        wearer, description of a different item, or the movement causing the shift.
        If unsure, an unrelated detail, an already settled state, or no contradiction,
        return answer=0, first=0, last=0. Never infer a new action.
        """;
    private sealed record SupersededMove(int Answer, int First, int Last);

    internal async Task<string> CurrentInstructionAsync(LightProduction state, LightScene scene, string earlier,
        CancellationToken token)
    {
        if (state.Wardrobe is not { Length: > 0 } wardrobe || draft.DetailMoments is not { Length: > 0 } moments ||
            !LightRoom.PositionAction(earlier)) return earlier;
        int first = Board.Snap(scene.Start), last = Board.Snap(scene.End);
        var later = (from garment in wardrobe
                     where garment.Card >= 1 && garment.Card <= Materials.Cards.Count
                     let card = Materials.Cards[garment.Card - 1]
                     where garment.During(first, last) is { Moves.Length: 0 }
                     from point in moments
                     where point.CardId == card.Id && garment.Changes.Any(c => LightCue.Contains(c.Evidence, point.Quote))
                     select new { wearer = card.Name, garment.Item, point.Quote }).Distinct().ToArray();
        if (later.Length == 0) return earlier;
        var words = Regex.Matches(earlier, @"\S+").ToArray();
        var (move, _) = await Ask(CheckEarlierMove, Encode(new
        {
            earlier,
            words = words.Select((w, index) => $"{index + 1}={w.Value}"),
            later = later.Select((a, index) => new { answer = index + 1, a.wearer, a.Item, a.Quote })
        }), Obj(("answer", Number(0, later.Length)), ("first", Number(0, words.Length)), ("last", Number(0, words.Length))),
            340, LightRules.SequenceReview, raw => Read<SupersededMove>(raw), token);
        if (move.Answer < 1 || move.Answer > later.Length || move.First < 1 || move.Last > words.Length ||
            move.First > move.Last || move.Last - move.First >= 9) return earlier;
        int start = words[move.First - 1].Index, end = words[move.Last - 1].Index + words[move.Last - 1].Length;
        var excerpt = earlier[start..end];
        if (!LightRoom.PositionAction(excerpt) || Regex.IsMatch(excerpt,
            @"(?i)[.!?;]\s|\b(?:camera|pov|shot|view|angle|ракурс|камер\w*|взгляд|объектив\w*)\b")) return earlier;
        // A shared noun is independent evidence. A coincidental verb (e.g. a shoe
        // sliding on the floor while a scarf slips) cannot cancel a different action.
        var roots = LightCue.Normal(excerpt).Split(' ').Where(w => w.Length >= 4 && !LightRoom.PositionAction(w))
            .Select(w => w[..4]).ToList();
        // Some old choices ended mid-word with a character in a third script.
        // Match a partial noun only at that damaged end, never in the middle.
        var broken = Regex.Match(excerpt, @"(?i)\b([а-яё]{3})[^\p{IsCyrillic}\p{IsBasicLatin}\s]$");
        if (end == earlier.Length && broken.Success) roots.Add(broken.Groups[1].Value.ToLowerInvariant());
        var replacement = later[move.Answer - 1];
        if (!LightCue.Normal(replacement.Quote + " " + replacement.Item).Split(' ')
                .Any(w => w.Length >= 4 && roots.Any(root => w.StartsWith(root, StringComparison.Ordinal)))) return earlier;
        var result = (earlier[..start].TrimEnd() + " " + earlier[end..].TrimStart()).Trim(' ', ',', '.', '–', '—');
        return Regex.Replace(result, @"(?i)\s+(?:и|and|с|with|в|in)$", "").TrimEnd(' ', ',');
    }
}