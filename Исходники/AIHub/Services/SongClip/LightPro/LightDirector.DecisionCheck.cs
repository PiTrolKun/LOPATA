using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // One question per obligation. Never turn lyrics, a mistaken identity or the answer to
    // a different question into new staging instructions. The renderer gets the original
    // decisions, even if a translated explanation is needed for the editor.
    private const string InspectLyrics = """
        Verify ONE explicit instruction against the actual staging and the English render command.
        The final field instruction is the ONLY requirement to check. It is the author's exact text.
        Treat a line in quotes as a time marker, not extra actions. Do not invent a literal gesture
        from the words of a song. Interpret negations and distinguishing physical features exactly.
        When staging gives an active beat, it isolates the exact time of the lyric within a longer shot.
        In the full render command inspect the matching action only, not the end of a previous gesture.
        A prior or subsequent action elsewhere in this shot cannot satisfy or contradict the targeted one.
        A mistaken identity describes a perception. The physical object really present must match the
        author's clarification, not the thing somebody imagined. Props in the background are irrelevant
        unless they are the target. An object without an accessory and one wearing it are different.
        Select action for a participant, object, feature, gesture or outcome. Select view ONLY when
        framing or angle is the sole concern. If a direction contains a gesture and an angle, both count.
        Briefly identify the required physical fact, then the actual observed fact in this shot.
        Check the intended action and the render command separately. Use 'fulfilled' for an equivalent
        staging. 'wrong' means an actual contradiction. 'missing' means a requested action, object or
        view is absent. Use 'irrelevant' only for background information, incomplete fragments or
        instructions for another moment. Do not require unrequested gestures, props or outcomes.
        When wrong or missing, state the discrepancy in one short sentence in authorLanguage.
        Otherwise use an empty explanation. No proposed edits. Do not mention field names or jargon.
        """;
    private const string DecisionCostume = """
        The current wardrobe is a LATER accepted constraint on the instruction. It overrides only
        the older descriptions of these items. No movement or alteration is allowed outside its moves.
        An empty moves list keeps the item's position fixed. Never demand a previous movement or
        exposure that violates this limit. Still check the viewpoint, object, action and framing.
        In required give only what must physically be present NOW. Ignore ANY references to a change
        in the fit of those garments in instruction when the current fit is fixed. An earlier wish
        for a moving garment is superseded, even if part of the same sentence as a camera request.
        If someone mistakes A for B, require A and its distinguishing features. B is ONLY an idea.
        Never demand B, the verbal description of the mistake, or the words of the song in the image.
        Require the distinguishing feature in the command explicitly, even when the object is dark.
        Use the active beat in English and the matching passage of the render for the same action.
        If the very same visible action is described in both, their verdicts must agree.
        """;
    private sealed record Observation(string Aspect, string Required, string Observed, string Staging, string Render,
        string Explanation);

    internal async Task<LightIssue?> CheckDecisionAsync(LightProduction state, LightScene scene, CancellationToken token)
    {
        var cues = LightCue.During(state, scene.Start, scene.End);
        var decisions = cues.Select(c => c.Evidence).Distinct().ToArray();
        var wardrobe = LightWardrobe.In(state, scene.Start, scene.End);
        var problems = new HashSet<string>();
        var violated = new HashSet<string>();
        var status = Choice("fulfilled", "wrong", "missing", "irrelevant");
        var schema = Obj(("aspect", Choice("action", "view")), ("required", Text(0, 170)), ("observed", Text(0, 180)),
            ("staging", status), ("render", status), ("explanation", Text(0, 240)));
        bool changeAction = false;
        foreach (var decision in decisions)
        foreach (var earlier in Regex.Split(decision, @"(?<=[.!?])\s+|\r?\n+")
            .Select(s => s.Trim()).Where(s => s.Length > 0).Distinct())
        {
            var instruction = await CurrentInstructionAsync(state, scene, earlier, token);
            if (string.IsNullOrWhiteSpace(instruction)) continue;
            var active = LightCue.ForPhrase(state, scene, cues.Where(c => c.Evidence == decision));
            object performance = active.Length == 0 ? new { scene.Action, scene.Result, scene.Camera }
                : new { activeBeat = active.Select(b => new { b.Action, b.Result, b.Note.Moment }), scene.Camera };
            if (wardrobe.Length > 0 && active.Length > 0)
                performance = new { activeBeat = active.Select(b => new { b.Note.Moment, b.Note.Result }), scene.Camera };
            var (check, _) = await Ask(wardrobe.Length > 0 ? InspectLyrics + "\n" + DecisionCostume : InspectLyrics, Encode(new
            {
                authorLanguage = Language,
                staging = performance,
                render = scene.Prompt, wardrobe = wardrobe.Length > 0 ? wardrobe.Select(w => w.Direction()) : null, instruction
            }), schema, 840, LightRules.SequenceReview, raw =>
            {
                var response = Read<Observation>(raw);
                static bool Valid(string x) => x is "fulfilled" or "wrong" or "missing" or "irrelevant";
                if (response.Aspect is not ("action" or "view") || !Valid(response.Staging) || !Valid(response.Render))
                    throw Invalid();
                return response;
            }, token);
            check = await VerifyExclusionAsync(instruction, check, active, wardrobe, scene.Prompt, token);
            if (check.Staging is not ("wrong" or "missing") && check.Render is not ("wrong" or "missing")) continue;
            violated.Add(earlier == instruction ? decision : decision.Replace(earlier, instruction, StringComparison.Ordinal));
            changeAction |= check.Aspect == "action";
            // A free-form explanation can introduce an option the author never gave.
            // Report the kind and location of the discrepancy. Quote the actual decision below.
            bool staging = check.Staging is "missing" or "wrong";
            bool command = check.Render is "missing" or "wrong";
            var where = staging && command ? "Both" : staging ? "Scene" : "Command";
            problems.Add(l("LightPro.Director.Timed" + (check.Aspect == "view" ? "View" : "Action") + where));
        }
        if (problems.Count == 0) return null;
        var wording = await ExplainAsync(violated.ToArray(), token);
        string proposal = l("LightPro.Director.TimedFix") + " " + string.Join(" ", wording);
        return new(scene.Index, 0, string.Join(" ", problems), proposal, Scope: changeAction ? "shot" : "camera");
    }

    private const string RouteClaim = """
        Match each claim to the author decision it is trying to enforce. This is classification of
        reports, not a judging of whether the report is true. The number of the shot in a claim may
        be wrong. If it alleges that a specific timed event is missing, premature, late, out of order,
        has the wrong object, physical gesture or camera angle, return the number of the corresponding
        decision. This includes claims proposing to repeat it or insert another shot to satisfy it.
        Return 0 for an independent fault, including actual repeated motions across cuts, contradictions
        between action and result, continuity errors or a separate interaction at a different time.
        Merely mentioning the same character, object or setting is insufficient. A mixed report with a
        second independent fault also returns 0. Do not repair anything.
        """;

    // A summary can move an event to a nearby but different line even if its own evidence is right.
    // Send all claims concerning that timed decision to the direct check, which runs unconditionally.
    private async Task<LightIssue[]> IndependentClaimsAsync(LightProduction state, LightScene[] bound,
        LightIssue[] reports, CancellationToken token)
    {
        if (bound.Length == 0 || reports.Length == 0) return reports;
        var decisions = bound.SelectMany(s => LightCue.During(state, s.Start, s.End))
            .Distinct().Select((c, i) => new { number = i + 1, line = c.Lyrics, choice = c.Evidence }).ToArray();
        var result = new List<LightIssue>();
        for (int first = 0; first < reports.Length;)
        {
            first += await Page(Math.Min(8, reports.Length - first), async count =>
            {
                var chunk = reports.Skip(first).Take(count).Select((issue, i) =>
                    new { key = "claim" + (i + 1), issue.Problem, issue.Proposal }).ToArray();
                var (route, _) = await Ask(RouteClaim, Encode(new { decisions, claims = chunk }),
                    Obj(chunk.Select(x => (x.key, Number(0, decisions.Length))).ToArray()),
                    400 + count * 130, LightRules.SequenceReview, raw =>
                    {
                        var answer = Read<Dictionary<string, int>>(raw);
                        if (chunk.Any(c => !answer.TryGetValue(c.key, out var n) || n < 0 || n > decisions.Length))
                            throw Invalid();
                        return answer;
                    }, token);
                for (int i = 0; i < count; i++)
                    if (route[chunk[i].key] == 0) result.Add(reports[first + i]);
                return count;
            });
        }
        return result.ToArray();
    }
}
