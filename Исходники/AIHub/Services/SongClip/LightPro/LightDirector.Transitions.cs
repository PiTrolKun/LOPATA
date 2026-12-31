using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // A whole-song reader sees summaries, not the shots. It can put a missing
    // camera motif at a section's first index even when its local reader already
    // chose a suitable nearby shot. Compare only these two independent accounts.
    private const string CameraOverlap = """
        Compare the two reported defects to the actual AUTHOR CORRECTION. Count independent
        directions from the author, not the number of readers, shots, examples or suggested fixes.
        The overview sees only a summary of the local reader's section. Its index marks the start
        of the section. A camera motif missing in that section is ONE omission, even if a general
        wish uses the plural. Report 'one' and the shared instruction number from correction if these describe
        the same missing camera direction and the local fix is only a change of view.
        Report 'both' for different instructions, subjects, separate required times, actual
        performance changes, explicit repetitions or uncertain matches. Use number 0 for 'both'. If either report involves an independent
        change, an exact lyric, two targets, two separate moments or a required repetition,
        answer 'both'. When unsure keep both. Do not invent a new correction.
        """;
    private sealed record CameraFinding(string Count, int Instruction);

    internal static bool SharedRequest(string source, string first, string second)
    {
        static string Phrase(string text) => " " + string.Join(" ", Regex.Matches(text.ToLowerInvariant(),
            @"[\p{L}\d]+").Select(x => x.Value)) + " ";
        var words = Phrase(source).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 3) return false;
        string a = Phrase(first), b = Phrase(second);
        for (int i = 0; i + 3 <= words.Length; i++)
        {
            var part = " " + string.Join(" ", words, i, 3) + " ";
            if (part.Length >= 15 && a.Contains(part) && b.Contains(part)) return true;
        }
        return false;
    }

    internal async Task ResolveCameraOverlapAsync(LightProduction state, LightScene[] scenes,
        IReadOnlyList<LightReading> readings, IReadOnlyList<int> starts, List<LightIssue> issues, CancellationToken token)
    {
        var request = draft.Correction?.Trim() ?? "";
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        if (readings.Count < 2 || starts.Count != readings.Count - 1 ||
            !Regex.IsMatch(request, @"\b(?:камер\w*|camera)\b", options) ||
            Regex.IsMatch(request, @"\d|\b(?:кажд\w*|обоих|обеих|дважды|всегда|везде|постоянно|every|each|both|twice|always)\b", options))
            return;
        var instructions = LightStoryClock.Sentences(request);
        bool Candidate(LightIssue x) => x.Earlier == 0 && x.Scope is "shot" or "camera" &&
            x.Decision == null && LightRevisionPolicy.Ready(scenes[x.Index - 1], x) &&
            scenes[x.Index - 1].EventIds.Length == 0 &&
            LightCue.During(state, scenes[x.Index - 1].Start, scenes[x.Index - 1].End).Length == 0 &&
            !state.Issues.Any(s => s.Index == x.Index && s.Accepted) &&
            Regex.IsMatch(x.Problem, @"\b(?:камер\w*|camera)\b", options);
        for (int page = 0; page < starts.Count; page++)
        {
            int start = starts[page];
            if (!readings[^1].Issues.Any(x => x.Index == start) ||
                readings[page].Issues.Any(x => x.Index == start)) continue;
            var summary = issues.Where(x => x.Index == start && Candidate(x)).ToArray();
            if (summary.Length != 1) continue;
            var global = summary[0];
            var matches = issues.Where(x => x.Index > start && Candidate(x) &&
                readings[page].Issues.Any(y => y.Index == x.Index) &&
                SharedRequest(request, global.Problem, x.Problem)).ToArray();
            if (matches.Length != 1) continue;
            var local = matches[0];
            var (answer, _) = await Ask(CameraOverlap, Encode(new
            {
                correction = instructions.Select((text,i) => new { number = i + 1, text }), overviewReport = global.Problem,
                localReport = local.Problem, localFix = local.Proposal
            }), Obj(("count", Choice("one", "both")), ("instruction", Number(0, instructions.Length))),
                340, LightRules.SequenceReview, raw => Read<CameraFinding>(raw), token);
            if (answer.Count != "one" || answer.Instruction < 1 || answer.Instruction > instructions.Length ||
                !SharedRequest(instructions[answer.Instruction - 1], global.Problem, local.Problem)) continue;
            issues.Remove(global);
            // Both offers passed the edit-scope check. This additional review
            // confirmed a change of view only. Do not regenerate the actor's actions.
            var view = local with { Scope = "camera" };
            issues[issues.IndexOf(local)] = view with
            {
                Repair = new("camera", 0, "", LightRevisionPolicy.Stamp(scenes[view.Index - 1], view))
            };
        }
    }

    // A summary may collapse two performances of one gesture into a single event. When an
    // adjacent pair is disputed, compare independently staged beats, not framing boilerplate.
    private const string ReplayCheck = """
        Read only this neighboring pair of shots. Compare the motion in each command in time order.
        The report describes a possible continuity error. Does the next instruction actually restart
        a physical action that was already performed in the previous one? An identical view, subject,
        outfit, pose or surroundings are not evidence of replay. A gesture that continues from its
        previous endpoint is not a replay either. Respect intentional repeats requested by the author.
        If the same gesture restarts without a reason, answer replay true. Name that gesture and propose
        one local action that starts at the preceding endpoint and keeps the new result, within the
        existing cut. Do not move an event to another shot. In all other cases return false and empty
        strings. Use one short plain sentence per field in authorLanguage. No technical labels.
        """;
    private sealed record ReplayVerdict(bool Replay, string Problem, string Proposal);

    internal static bool SharedMotion(IEnumerable<string> first, IEnumerable<string> next)
    {
        static IEnumerable<string> Phrases(string text)
        {
            var words = Regex.Matches(text.ToLowerInvariant(), @"\b[\p{L}\d]+\b")
                .Select(m => m.Value).Where(t => t is not ("a" or "an" or "the")).ToArray();
            for (int i = 0; i + 6 <= words.Length; i++)
                yield return string.Join(" ", words, i, 6);
        }
        var phrases = first.SelectMany(Phrases).ToHashSet(StringComparer.Ordinal);
        return next.SelectMany(Phrases).Any(phrases.Contains);
    }

    private async Task<LightIssue?> RecheckBeatAsync(LightProduction state, LightScene[] scenes, int index,
        LightIssue[] claims, CancellationToken token)
    {
        if (index < 2 || !claims.Any(c => c.Earlier == index - 1) || state.Board is not { } board) return null;
        var left = FrameAt(state, board.Analysis.Slots[index - 2]).Context.Phases;
        var right = FrameAt(state, board.Analysis.Slots[index - 1]).Context.Phases
            .Where(p => !p.Continuation && left.All(a => a.Source != p.Source)).ToArray();
        if (!SharedMotion(left.Select(p => p.Action), right.Select(p => p.Action))) return null;
        var earlier = scenes[index - 2];
        var current = scenes[index - 1];
        var (reply, _) = await Ask(ReplayCheck, Encode(new
        {
            authorLanguage = Language, draft.Intent,
            requested = LightCue.During(state, earlier.Start, current.End),
            reports = claims.Where(c => c.Earlier == earlier.Index).Select(c => c.Problem),
            previous = left.Select(p => new { p.Action, p.Result, p.Completes }),
            next = right.Select(p => new { p.Action, p.Result, p.Completes }),
            previousCommand = earlier.Prompt, nextCommand = current.Prompt
        }), Obj(("replay", new { type = "boolean" }), ("problem", Text(0, 250)), ("proposal", Text(0, 250))),
            580, LightRules.SequenceReview, raw =>
            {
                var verdict = Read<ReplayVerdict>(raw);
                if (verdict.Replay && (string.IsNullOrWhiteSpace(verdict.Problem) ||
                    string.IsNullOrWhiteSpace(verdict.Proposal))) throw Invalid();
                return verdict;
            }, token);
        if (!reply.Replay) return null;
        var text = await ExplainAsync([reply.Problem, reply.Proposal], token);
        return new(index, index - 1, text[0], text[1], Scope: "shot");
    }
}
