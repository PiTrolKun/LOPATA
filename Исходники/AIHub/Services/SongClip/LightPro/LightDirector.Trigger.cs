using System.IO;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    private sealed record TriggerReview(string Verdict, string Evidence, string Gesture, string ActionSummary);

    private sealed record ReactionReview(string Verdict, string Evidence, string Reaction);

    private const string InspectReaction = """
        An approved costume change is already scheduled. Check only the wearer's physical response
        explicitly required by the author's outcome. Does the staged moment or result already show
        that response, even in different words? If so, return keep with blank evidence and reaction.
        Also keep if outcome just states what happens to a garment, needs a different character,
        conflicts with the approved fit, or contains no explicit gesture or posture.
        If a required response is missing and fits after the staged result, return missing. Quote
        the gesture exactly from outcome in evidence. In reaction give ONLY that missing gesture in
        one short English sentence, at most 85 characters. Use the same wearer and visible layers.
        Preserve all clothing and coverage. Do not repeat how the item changed, introduce any other
        action, undress anyone, interpret the mood, direct the camera or restate the staged result.
        """;

    // The change to an item and the wearer's response are distinct. A scheduled
    // change alone does not establish that the actor did what the author asked.
    internal async Task<LightBeat> CheckReactionAsync(LightProduction state, LightBeat beat, double start, double end,
        CancellationToken token)
    {
        if (beat.EventIds.Length == 0 || state.Wardrobe is not { Length: > 0 }) return beat;
        var active = LightWardrobe.In(state, start, end);
        foreach (var owner in active.Where(w => w.Moves.Length > 0).Select(w => w.Card).Distinct())
        {
            if (owner < 1 || owner > Materials.Cards.Count || beat.VisibleOwners?.Contains(owner) != true) continue;
            var card = Materials.Cards[owner - 1];
            var worn = active.Where(w => w.Card == owner).ToArray();
            foreach (var e in card.Events.Where(e => beat.EventIds.Contains(e.Id) && !string.IsNullOrWhiteSpace(e.Result)))
            {
                var source = $"{e.Action} {e.Result}".Trim();
                if (!worn.Any(w => w.Moves.Any(m => m.Evidence == source))) continue;
                var note = beat.Note;
                var (review, _) = await Ask(InspectReaction, Encode(new
                {
                    wearer = card.Name, outfit = worn.Select(w => w.Direction()), e.Action, outcome = e.Result,
                    note.Moment, note.Result
                }), Obj(("verdict", Choice("keep", "missing")), ("evidence", Text(0, 130)), ("reaction", Text(0, 110))),
                    350, LightRules.SequenceReview, raw => Read<ReactionReview>(raw), token);
                if (review.Verdict != "missing" || string.IsNullOrWhiteSpace(review.Evidence) ||
                    LightCue.Normal(review.Evidence).Length < 3 || !LightCue.Contains(e.Result, review.Evidence) ||
                    string.IsNullOrWhiteSpace(review.Reaction) || !EnglishText(review.Reaction) ||
                    MayChangeFit(review.Reaction) && LightWardrobe.RefersToClothing(review.Reaction, worn) ||
                    LightCue.Contains(note.Moment + " " + note.Result, review.Reaction) ||
                    RequiredVocalCards(start, end).Length != 0 && SongClipScoreRender.HidesMouth(review.Reaction)) continue;
                var result = string.IsNullOrWhiteSpace(note.Result) ? review.Reaction.Trim()
                    : note.Result.TrimEnd(' ', '.') + ". " + review.Reaction.Trim();
                var updated = note with { Result = result };
                if (Board.Valid(updated)) beat = beat with { Note = updated, Result = result };
            }
        }
        return beat;
    }

    private const string InspectTrigger = """
        Audit the physical cause of one approved costume change. Focus on the wearer's explicit gesture,
        not the clothing movement. The result can have the correct place, amount and fit but omit its cause.
        First look at instruction. Is there a specific physical action the wearer must perform to cause
        the change? A location, amount, permission, time or the changing fabric itself is not a gesture.
        If none is explicitly requested, return keep. If moment or result already depicts the gesture
        (even in other words), return keep. For keep leave all other fields empty.
        Otherwise return missing. In evidence copy ONLY the exact phrase requesting the gesture from
        instruction, including the verb or action noun. No translation or paraphrase of this quote.
        In gesture write ONE short complete ENGLISH sentence depicting the missing physical action,
        with the existing subject and direction. It will be added to moment. No garment change, clothing
        description, repetition of the current action, explanation, camera change, dialogue or reaction.
        In actionSummary briefly describe the combined existing action and added gesture in authorLanguage.
        The separate result is already recorded and should not be repeated.
        """;

    // Match the exact agreed answer, owner, story occurrence and interval. A description
    // of the same item elsewhere must never restart the action that changed its fit.
    internal async Task<LightBeat> CheckTriggerAsync(LightProduction state, LightBeat beat, double start, double end,
        bool editing, CancellationToken token)
    {
        if (draft.DetailMoments is not { Length: > 0 } moments || state.StoryClock is not { } clock ||
            state.Wardrobe is not { Length: > 0 }) return beat;
        var first = Board.Snap(start);
        var last = Board.Snap(end);
        var seen = new HashSet<(int, string)>();
        foreach (var piece in LightWardrobe.In(state, start, end))
        {
            if (piece.Moves.Length == 0 || piece.Card < 1 || piece.Card > Materials.Cards.Count) continue;
            var card = Materials.Cards[piece.Card - 1];
            foreach (var point in moments.Where(m => m.CardId == card.Id))
            {
                if (!clock.Passages.Any(p => p.Number == point.Number && p.Text == point.Passage &&
                          p.Frame >= first && p.Frame < last) ||
                    !piece.Moves.Any(m => LightCue.Contains(m.Evidence, point.Quote)) ||
                    !seen.Add((piece.Card, point.Quote))) continue;
                var note = beat.Note;
                var (review, _) = await Ask(InspectTrigger, Encode(new
                {
                    authorLanguage = Language, wearer = card.Name, instruction = point.Quote, note.Moment, note.Result
                }), Obj(("verdict", Choice("keep", "missing")), ("evidence", Text(0, 130)),
                    ("gesture", Text(0, 125)), ("actionSummary", Text(0, 380))),
                    520, LightRules.SequenceReview, raw => Read<TriggerReview>(raw), token);
                if (review.Verdict != "missing" || string.IsNullOrWhiteSpace(review.Evidence) || LightCue.Normal(review.Evidence).Length < 3 ||
                    !LightCue.Contains(point.Quote, review.Evidence) || string.IsNullOrWhiteSpace(review.Gesture) ||
                    string.IsNullOrWhiteSpace(review.ActionSummary) || !EnglishText(review.Gesture) ||
                    LightCue.Contains(note.Moment + " " + note.Result, review.Gesture) ||
                    MayChangeFit(review.Gesture) && LightWardrobe.RefersToClothing(review.Gesture, [piece]) ||
                    RequiredVocalCards(start, end).Length != 0 && SongClipScoreRender.HidesMouth(review.Gesture)) continue;
                var updated = note with { Moment = note.Moment.TrimEnd(' ', '.') + ". " + review.Gesture.Trim() };
                if (!Board.Valid(updated)) continue;
                if (editing) throw new InvalidDataException("LightPro.Detail.ConflictingGesture");
                beat = beat with { Note = updated, Action = review.ActionSummary };
            }
        }
        return beat;
    }
}
