using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIHub.Services.VideoPreparation;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal sealed partial class LightRoom
{
    internal async Task StoryAsync(string change, bool alternate, Action save, CancellationToken token, bool alignDetails = false)
    {
        var previous = Draft.Story;
        var editing = previous.Length > 0 && (alternate || change.Length > 0 || alignDetails);
        if (editing) Draft.Revoke();
        if (editing && LightRevisionPolicy.Scope(change, "story") == "requirements")
            throw new InvalidDataException("LightPro.Director.RequirementEdit");
        var story = previous;
        var moments = Draft.DetailMoments;
        var vocals = Draft.VocalPolicy;
        if (previous.Length == 0 || editing)
        {
            if (previous.Length == 0 || !Draft.VocalPolicyChecked || change.Length > 0) vocals = await VocalRequestAsync(change, token);
            var result = await AskAsync(SystemText("""
                Write a complete readable visual story with a beginning, change and actual final image, in 3 to 7 short paragraphs.
                Keep the author's exact mandatory events, causal order and results. Place each once unless repetition was expressly requested.
                Respect screen duration. Never invent a second hero from a costume reference. No shot numbers, headings, technical notes or quotes from the lyrics.
                Explicit author answers and corrections override prior proposals or superseded details on cards.
                Track who already exists, who is created later and when. Preserve each person's own clothes,
                materials, proportions and role. Treat acceptedDetails and layer constraints as binding.
                Each adjustment of a garment changes its position once. Preserve that position until another explicit action.
                Describe camera angles in everyday language with no technical abbreviations or parenthetical translations.
                No repeated drift, redesign or damage without the author's instruction. Do not invent a hidden layer's details.
                A standing vocal framing rule, if supplied, applies throughout the story, even in detail views.
                Only when this rule is supplied, keep the singer visible alongside the action throughout every vocal phrase.
                If editing, apply only the requested change and consequences, retaining unaffected paragraphs.
                If alignDetails, keep the same plot verbatim except where needed to reconcile newly accepted details.
                Do not repeat an unresolved question or insert unrelated technical descriptions into the narrative.
                """ + "\n" + LightRules.H3), Pack(new { standingVocalFraming = vocals?.Instruction, approvedIntent = Draft.Intent, acceptedProposal = Draft.Suggestion,
                    Draft.Delegated, alignDetails, format = Draft.Vertical ? "9:16" : "16:9", previous, instructions = change, distinctAlternative = alternate }),
                Obj(("story",Str(3500))), 1650, LightRules.Story, token,
                r => InInterfaceLanguage(Read(r,"story")));
            (story, moments) = await AlignProseAsync(Require(result, "story"), change, token);
            if (editing)
            {
                if (!alignDetails && !LightRevisionPolicy.Changed(previous, story)) throw new InvalidDataException("LightPro.Director.NotApplied");
            }
            else
            {
                Draft.VocalPolicy = vocals;
                Draft.VocalPolicyChecked = true;
                Draft.ChangeStory(story, change);
                Draft.DetailMoments = moments;
                save();
            }
        }
        if (!editing && Draft.StoryChecked) return;
        var check = await AskAsync(SystemText("""
            Reread the whole story as an independent continuity editor. Compare it to explicit author instructions and the song.
            Flag only concrete contradictions, missing required events, reversed causality, unexplained repetitions or impossible object locations.
            Treat the latest accepted details as more authoritative than the older idea and any generated summary.
            One approved motion is not permission to repeat it. Protect all unchanged layers, even at the ending.
            Check the standing vocal framing rule against the whole story. Flag any instruction to hide a required singer.
            Track each subject from first appearance through changes of state and the final image. Check clothing, appearance,
            scale and materials against their own cards. Distinguish an author's answer from unchosen alternatives in a question.
            Copy fragment verbatim from the source. Explain the violated condition and consequence in reason,
            and the specific local fix in replacement. Both explanations must use the interface language.
            Set scope to story for a local text fix. A conflict in the source event result itself belongs to requirements,
            never ask to rewrite a correct story to match an older, explicitly corrected result.
            If revising a previous story, mark applied true only if the requested change is visible, with independent choices preserved.
            Otherwise applied is true.
            Empty issues if no defect. Do not flag intentional repeats explicitly accepted by the user.
            """), Pack(new { standingVocalFraming = vocals?.Instruction, approvedIntent = Draft.Intent, approvedProposal = Draft.Suggestion, Draft.Delegated,
                previous = editing ? previous : null, instructions = change, distinctAlternative = alternate, story }),
            Obj(("applied", new { type = "boolean" }), ("issues", Arr(Obj(("fragment", Str(150)), ("reason", Str(185)),
                ("replacement", Str(200)), ("scope", new { type = "string", @enum = new[] { "story", "requirements" } })), 4))),
            1150, LightRules.StoryReview, token, r => r.GetProperty("issues").EnumerateArray().All(
                issue => InInterfaceLanguage(Read(issue,"reason"),Read(issue,"replacement"))));
        if (editing && !alignDetails && !check.GetProperty("applied").GetBoolean()) throw new InvalidDataException("LightPro.Director.NotApplied");
        var warnings = check.GetProperty("issues").EnumerateArray().Select(i =>
            new LightWarning(Read(i,"fragment"), Require(i,"reason"), Require(i,"replacement"), Scope: Require(i,"scope"))).ToArray();
        token.ThrowIfCancellationRequested();
        if (editing && previous != story)
        {
            Draft.ChangeStory(story, change);
            Draft.VocalPolicy = vocals;
            Draft.VocalPolicyChecked = true;
        }
        Draft.DetailMoments = moments;
        Draft.Warnings = warnings;
        Draft.StoryChecked = true;
        Draft.Record("story.review", check.GetRawText());
        save();
    }
}
