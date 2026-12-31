using System.Text.RegularExpressions;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    private sealed record ObjectDetail(string Verdict, string Evidence, string Original, string Specific);

    private const string InspectObject = """
        Check a single interaction target. The author can distinguish objects by a feature that one
        has and another lacks. Find any EXACT physical qualifier in the instruction about the real object.
        A mistaken identity is not the physical target. Darkness is NOT absence of an accessory.
        If the object is already named in moment or result but a distinguishing feature is missing,
        return specify. In evidence quote the qualifier EXACTLY from instruction in its original language.
        In original copy the exact English noun phrase for that target ONCE from moment or result.
        In specific return that SAME English noun phrase with the distinguishing feature made explicit.
        Keep the original article and existing correct adjectives. Use an explicit 'without' for
        a missing accessory. Do not copy the imagined object, introduce a second target or add an action.
        Otherwise return keep with blank fields. Keep if the target is entirely absent or if the phrase
        refers only to the camera, mood, style, a person, costume, song lyrics or the background.
        """;

    // Complete a noun phrase only. Changing an action or adding a missing interaction
    // needs a separate review, and a manual revision is checked but never overwritten.
    internal async Task<LightBeat> ClarifyTargetAsync(LightProduction state, LightBeat beat, double start, double end,
        CancellationToken token)
    {
        foreach (var instruction in LightCue.During(state, start, end).Select(c => c.Evidence).Distinct())
        {
            var change = await TargetChangeAsync(instruction, beat, LightWardrobe.In(state, start, end), token);
            if (change == null) continue;
            var revised = change.Value.Note;
            // Translate the corrected pair in the normal explanation pass, so that a
            // pre-existing summary mentioning the ambiguous noun cannot survive.
            beat = beat with { Note = revised, Action = revised.Moment, Result = revised.Result! };
        }
        return beat;
    }

    private async Task<(Board.Note Note, string Original, string Specific)?> TargetChangeAsync(string instruction,
        LightBeat beat, LightWearView[] wardrobe, CancellationToken token)
    {
        var note = beat.Note;
        var (detail, _) = await Ask(InspectObject, Encode(new { instruction, note.Moment, note.Result }),
            Obj(("verdict", Choice("keep", "specify")), ("evidence", Text(0, 130)), ("original", Text(0, 95)),
                ("specific", Text(0, 135))), 390, LightRules.SequenceReview, raw => Read<ObjectDetail>(raw), token);
        if (detail.Verdict != "specify" || string.IsNullOrWhiteSpace(detail.Evidence) ||
            LightCue.Normal(detail.Evidence).Length < 3 || !LightCue.Contains(instruction, detail.Evidence) ||
            string.IsNullOrWhiteSpace(detail.Original) || string.IsNullOrWhiteSpace(detail.Specific)) return null;
        var original = detail.Original.Trim().TrimEnd('.');
        var specific = detail.Specific.Trim().TrimEnd('.');
        if (original.Length < 2 || !EnglishText(specific) || MayChangeFit(specific) ||
            LightWardrobe.RefersToClothing(original, wardrobe) || LightWardrobe.RefersToClothing(specific, wardrobe) || Regex.IsMatch(specific, @"[.!?;:\r\n]") ||
            LightCue.Normal(specific) == LightCue.Normal(original) ||
            LightCue.Contains(note.Moment + " " + note.Result, specific) ||
            !LightCue.Normal(original).Split(' ').Any(w => w.Length > 1 && w is not ("an" or "the" or "of" or "in" or "on")
                && LightCue.Contains(specific, w))) return null;
        var target = new Regex(@"(?<!\w)" + Regex.Escape(original) + @"(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (target.Count(note.Moment) + target.Count(note.Result ?? "") != 1) return null;
        // A model can quote just the noun after an existing adjective, then repeat
        // that adjective in its expansion. Consume only matching, adjacent words.
        var phrase = target;
        var noun = target.Match(specific);
        if (noun.Success)
        {
            var before = Regex.Escape(specific[..noun.Index]);
            var after = Regex.Escape(specific[(noun.Index + noun.Length)..]);
            phrase = new Regex($@"(?:(?<!\w){before})?{target}(?:{after}(?!\w))?", target.Options);
        }
        string Insert(string text) => phrase.Replace(text, _ => specific);
        var revised = note with { Moment = Insert(note.Moment), Result = Insert(note.Result ?? "") };
        if (!Board.Valid(revised)) return null;
        return (revised, original, specific);
    }

    private static bool NearMiss(string value) => Regex.IsMatch(value,
        @"(?i)\b(?:(?:чуть|едва)\s+(?:было\s+)?не|почти|almost|nearly|narrowly\s+avoid\w*)\s+\p{L}");

    private sealed record IncompleteAction(string Verdict, string Evidence, string Observed, string Action);
    private const string InspectNearMiss = """
        Compare one physical NEAR MISS the author explicitly asks to see with the existing action.
        First fill evidence from instruction: quote the EXACT phrase including the near miss modifier
        and verb. For a quantity, description, clothing, camera move, dialogue, intention, different
        subject, absent prop, incompatible result or unrelated request use empty evidence.
        Next fill observed: copy ONLY the exact phrase from moment or result which depicts the danger
        of the event almost happening. An intact object, a safe outcome, holding something steady,
        catching one's breath or recovering afterwards do NOT show a near miss. A risk must be visible.
        If there is no such phrase leave observed empty. Never copy observed from instruction.
        Choose missing if evidence is nonempty and observed is empty. In that case provide action:
        ONE short English sentence using 'almost' or 'nearly' with the same subject and the exact
        uncompleted action. No actual completion, new events, objects, recovery, wardrobe or camera
        direction. Otherwise choose keep and leave action empty.
        """;

    // A gesture and its almost-completed consequence are separate facts. Restore
    // only the missing consequence in the beat containing the start of the line.
    internal async Task<LightBeat> CompleteNearMissAsync(LightProduction state, LightBeat beat, double start,
        double end, CancellationToken token)
    {
        foreach (var instruction in LightCue.During(state, start, end)
            .Where(c => c.Start >= start && NearMiss(c.Evidence)).Select(c => c.Evidence).Distinct())
        {
            var note = beat.Note;
            if (NearMiss(note.Moment + " " + note.Result)) continue;
            var (answer, _) = await Ask(InspectNearMiss, Encode(new { instruction, note.Moment, note.Result }),
                Obj(("evidence", Text(0, 130)), ("observed", Text(0, 145)),
                    ("verdict", Choice("keep", "missing")), ("action", Text(0, 105))),
                340, LightRules.SequenceReview, raw => Read<IncompleteAction>(raw), token);
            if (answer.Verdict != "missing" || !string.IsNullOrWhiteSpace(answer.Observed) ||
                string.IsNullOrWhiteSpace(answer.Evidence) ||
                !NearMiss(answer.Evidence) || !LightCue.Contains(instruction, answer.Evidence) ||
                string.IsNullOrWhiteSpace(answer.Action) || !NearMiss(answer.Action) ||
                !EnglishText(answer.Action) || Regex.IsMatch(answer.Action.Trim().TrimEnd('.'), @"[.!?;:\r\n]") ||
                LightWardrobe.NamesGarment(answer.Action, LightWardrobe.In(state, start, end)) ||
                RequiredVocalCards(start, end).Length != 0 && SongClipScoreRender.HidesMouth(answer.Action)) continue;
            var revised = note with { Moment = note.Moment.TrimEnd(' ', '.') + ". " + answer.Action.Trim() };
            if (Board.Valid(revised)) beat = beat with { Note = revised, Action = revised.Moment };
        }
        return beat;
    }

    // When the author distinguishes one object by the absence of an accessory,
    // a generic noun can look correct to the reviewer. Ask the same, more specific
    // feature check used during staging. Do not edit the existing scene during review.
    private async Task<Observation> VerifyExclusionAsync(string instruction, Observation verdict, LightBeat[] active,
        LightWearView[] wardrobe, string prompt, CancellationToken token)
    {
        if (active.Length != 1 || verdict.Aspect != "action" ||
            verdict.Staging != "fulfilled" || verdict.Render != "fulfilled" ||
            !Regex.IsMatch(instruction, @"(?i)\b(?:без|without|lacking)\s+\p{L}")) return verdict;
        var change = await TargetChangeAsync(instruction, active[0], wardrobe, token);
        if (change is not { } target ||
            !Regex.IsMatch(target.Specific, @"(?i)\b(?:without|lacking|un\w+|no|\w+less)\b")) return verdict;
        return verdict with
        {
            Staging = "missing",
            Render = LightCue.Contains(prompt, target.Original) && !LightCue.Contains(prompt, target.Specific)
                ? "missing" : verdict.Render
        };
    }
}