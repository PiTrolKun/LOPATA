using System.IO;
using System.Text.RegularExpressions;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // A structured position can still be contradicted by a free-form action,
    // e.g. a character waves and the narrator adds a hat sliding down.
    private const string InspectFit = """
        Audit ONLY the garment motion in this one beat. There is a separate, authoritative list of
        wardrobe moves. Each was approved at its own time. An empty moves list means unchanged fit.
        Look for movement RELATIVE TO THE WEARER'S BODY. Check every clause of both moment and result,
        including incidental details after a comma. A garment moving along a body part, even just slightly,
        is a fit change. It need not fall off or stop covering the body. A sleeve riding up an arm or a cap
        sliding over the eyes changes the fit even if caused by a normal gesture. Return conflict for any
        such displacement, change of fastening, damage, coverage or outfit that has no matching move.
        A change in pose or travel through space WITH the body is different. Shoes sliding on the ground,
        a swinging arm in a sleeve, touching an item, pulling on it without a stated change in position,
        wind moving the fabric and an unsuccessful attempt to adjust it are keep. Keep unclear cases and
        changes already supported by moves. Do not assign someone else's clothing to this character.
        Distinguish an ATTEMPT from a CHANGE. Touching a strap is allowed. A strap then shifting even
        slightly, fabric bunching at a new position, or a garment ending lower is a change.
        For conflict give TWO independent exact quotations. Copy only words from moment into evidence,
        and only words from result into resultEvidence. Include the verb. Use one continuous substring
        from EACH affected field. Do not join quotations or add labels. If that field has no change,
        its evidence MUST be empty. Do not quote the acting gesture when only its result is wrong.
        Remove only that extra change. Leave the pose, gesture, camera, contact,
        reaction, names, other objects, timing and outcome intact. Correct moment and result in English.
        Supply matching actionSummary and resultSummary in authorLanguage, without technical terms.
        For keep, return empty strings in all remaining fields. Do not invent actions or new clothing.
        """;
    private sealed record FitEvidence(string Evidence, string ResultEvidence);
    private sealed record FitText(string Moment, string Result);
    private sealed record FitCheck(string Moment, string Result, string ActionSummary, string ResultSummary,
        string Verdict = "keep", string Evidence = "", string ResultEvidence = "");

    private static readonly Regex FitAction = new(
        @"\b(?:slip(?:s|ped|ping)?|slid(?:e[sd]?|ing)?|rid(?:e[sd]?|ing)\s+(?:up|down)|bunch\w*|(?:sits?|rests?|hangs?|is|are)\s+(?:slightly\s+)?(?:lower|higher)|droop\w*|sag\w*|adjust(?:s|ed|ing)?|shift(?:s|ed|ing)?|loosen\w*|tear\w*|rip(?:s|ped|ping)?|snap(?:s|ped|ping)?|torn|broken|break\w*|unfasten\w*|fasten\w*|(?:un)?button\w*|(?:un)?zip\w*|tug\w*|pull\w*|remove\w*|replac\w*|reveal\w*|expos\w*|tighten\w*|straighten\w*|chang\w*|uncover\w*|dress(?:es|ing)|(?:put\w*|tak\w*|took|fall\w*|fell|drop\w*|mov\w*|roll\w*) (?:on|off|up|down|lower|higher))\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool MayChangeFit(string text) => FitAction.IsMatch(text);

    internal async Task<LightBeat> CheckFitAsync(LightProduction state, LightBeat beat, double start, double end,
        bool editing, CancellationToken token)
    {
        if (state.Wardrobe is not { Length: > 0 }) return beat;
        var note = beat.Note;
        var action = note.Moment + " " + note.Result;
        if (beat.EventIds.Length > 0 || !FitAction.IsMatch(action)) return beat;
        var outfits = LightWardrobe.In(state, start, end);
        if (!LightWardrobe.RefersToClothing(action, outfits)) return beat;
        var schema = Obj(("verdict", Choice("keep", "conflict")), ("evidence", Text(0, 170)), ("resultEvidence", Text(0, 170)),
            ("moment", Text(0, 420)), ("result", Text(0, 180)),
            ("actionSummary", Text(0, 380)), ("resultSummary", Text(0, 210)));
        var (decision, _) = await Ask(InspectFit, Encode(new
        {
            authorLanguage = Language, wardrobe = outfits.Select(w => w.Direction()),
            note.Moment, note.Result
        }), schema, 900, LightRules.SequenceReview, raw => Read<FitCheck>(raw), token);

        // A non-literal objection cannot silently replace an action. Leave it for
        // the independent review of the final H3 command and all source decisions.
        if (decision.Verdict != "conflict") return beat;
        // A conflict alone is insufficient. If the reviewer left both fields blank, ask once
        // for independent evidence, without its proposed revision or a presumption of error.
        if (string.IsNullOrWhiteSpace(decision.Evidence) && string.IsNullOrWhiteSpace(decision.ResultEvidence))
        {
            var (quotes, _) = await Ask("""
                Locate any actual change of clothing position relative to the body, which is not listed
                in moves. Treat moment and result separately. Quote the exact English words with the verb.
                For example if the action is a pull and the result is that material gathers at a new place,
                only resultEvidence should contain the description of that gathering. Sliding across the
                ground, attempting an adjustment and simply touching fabric do not change the fit.
                evidence must be copied from moment only. resultEvidence must be copied from result only.
                Leave each field empty if there is no unsupported displacement in that part.
                """, Encode(new { note.Moment, note.Result, wardrobe = outfits.Select(w => w.Direction()) }),
                Obj(("evidence", Text(0, 170)), ("resultEvidence", Text(0, 170))),
                250, LightRules.SequenceReview, raw => Read<FitEvidence>(raw), token);
            decision = decision with { Evidence = quotes.Evidence, ResultEvidence = quotes.ResultEvidence };
        }
        static bool Supported(string original, string quote) =>
            LightCue.Contains(original, quote) && FitAction.IsMatch(quote);
        bool keepAction = !Supported(note.Moment, decision.Evidence);
        bool keepResult = !Supported(note.Result ?? "", decision.ResultEvidence);
        if (keepAction && keepResult) return beat;
        var remove = new[] { keepAction ? "" : decision.Evidence, keepResult ? "" : decision.ResultEvidence }
            .Where(s => s.Length > 0).ToArray();
        if (editing) throw new InvalidDataException("LightPro.Detail.ConflictingFit");
        var revised = Repair(decision);
        if (revised != null) return revised;

        // A reviewer can identify an unsupported movement and still copy the original verbatim.
        // Request a correction only in that case, with the offending clause isolated.
        var (rewrite, _) = await Ask("""
            Make a local edit. Omit the unsupported motion quoted in remove entirely, including the verb.
            A character can still make the original gesture while the garment stays put.
            A visible layer or cuff can already be visible without any change to the outfit.
            Preserve an attempted adjustment as an attempt with unchanged fit. Write complete clauses.
            Keep the other action, direction of travel, expression, people, objects and result intact.
            Keep the original proper names. Write only the corrected moment and result in English.
            No comments, negative instructions or new movements.
            """, Encode(new { note.Moment, note.Result, remove }),
            Obj(("moment", Text(3, 420)), ("result", Text(3, 180))),
            380, LightRules.Staging, raw => Read<FitText>(raw), token);
        // Translation is independent, alongside the other beat summaries in the current page.
        return Repair(new(rewrite.Moment, rewrite.Result, rewrite.Moment, rewrite.Result)) ?? beat;

        LightBeat? Repair(FitCheck fix)
        {
            var replacement = note with
            {
                Moment = keepAction ? note.Moment : fix.Moment,
                Result = keepResult ? note.Result : fix.Result
            };
            var changed = replacement.Moment + " " + replacement.Result;
            if (string.IsNullOrWhiteSpace(replacement.Moment) || string.IsNullOrWhiteSpace(replacement.Result) ||
                !Board.Valid(replacement) || !EnglishText(changed) || remove.Any(quote => LightCue.Contains(changed, quote)) ||
                Regex.IsMatch(changed, @"\s+[,;.]") ||
                string.IsNullOrWhiteSpace(fix.ActionSummary) || string.IsNullOrWhiteSpace(fix.ResultSummary) ||
                (RequiredVocalCards(start, end).Length != 0 && SongClipScoreRender.HidesMouth(changed))) return null;
            return beat with
            {
                Note = replacement,
                Action = keepAction ? beat.Action : fix.ActionSummary,
                Result = keepResult ? beat.Result : fix.ResultSummary
            };
        }
    }
}