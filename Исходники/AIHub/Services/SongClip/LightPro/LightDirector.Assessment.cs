using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // A summary is useful for finding evidence. It is not proof that the right
    // object was used at the right moment. Confirm against the compiled commands.
    private const string Inspect = """
        Audit the supplied targets independently against the WHOLE song. The summaries and reports may be wrong.
        Only the supplied actual actions, lyrics and compiled prompts establish what was staged. Judge the
        reported fault at the requested index. Never raise a different problem between two other shots here.
        Refer only to earlier shot numbers included in actual. Do not repair a summary. A similar object in
        the background can coexist with the interaction specified for the character.
        The numbered lyric events in the timeline have their OWN separate check of the actual shots. They
        are fixed, in that exact order, even when a summary or proposed story suggests another chronology.
        For ANY claim about a lyric event's timing, order, presence, subject or angle return 'lyric'. The
        lyric check handles those at the actual line. Its findings are final and listed in checkedAtLyrics.
        If an index in checkedAtLyrics has no correction, its decision was verified as already fulfilled.
        A claim about that decision is always 'lyric'. NEVER rediscover, move or repeat that interaction here.
        Check only UNRELATED faults on those shots. If an unrelated fault exists, identify just that fault.
        Check a claimed missing episode against ALL summaries and the actual evidence. Never ask to repeat it
        later if it already happened. Trace back to the earliest numbered shot where the explicit decision
        really fails. Do not silently drop a genuine omission just because the summary sounds right.
        Give one verdict under each requested key (s0001 means shot 1). Use 'clear' and an empty issues array
        for a false report, an acceptable shot or a conflict actually belonging to another requested target.
        Do not file corrections about reviews, prompts, wording, summaries or reports. Correct only the actual
        performance or camera. General wishes, recurring motifs and camera angles are not mandatory in every
        single shot. Respect specific lyric bindings ahead of a presumed chronological order. Ignore a previously
        accepted exception on an unchanged shot. Use 'conflict' only for a demonstrable error on THIS shot.
        Report each concrete fault once at the FIRST affected target. Omit a report refuted by evidence.
        Check confirmed layers and their visibility in the actual prompts, including accepted changes.
        The wardrobeTimeline gives each scheduled change by shot number. After it, showing the resulting
        position is REQUIRED, not a mistake or a replay. Similar gestures may recur at the same place.
        A minor descriptive difference is not a contradiction if both physical facts can coexist.
        Do not change the story to suit a guess about scenery, offscreen details or illumination.
        Ignore unrelated issues outside these targets. Do not infer errors from a gap between excerpts.
        Return the earlier related shot or 0, the actual problem and ONE possible correction
        within that existing shot. Preserve the song clock. Describe the subject, action and intended result.
        Use scope shot for action, camera for view only, opening for one inherited fact, requirements for
        changing a mandatory author outcome. Use structure ONLY when no local solution preserves the intent.
        Never propose a new cut, splitting or merging as a local solution.
        Use one short, complete sentence of 18 words or less for each field. Translate all jargon, including
        any camera words. No English glosses in parentheses, words like binding, label codes or field names.
        Use authorLanguage for problem and proposal including descriptions of English details.
        """;
    private sealed record Finding(int Earlier, string Scope, string Problem, string Proposal);
    private sealed record Inspection(Finding[] Issues, string Verdict);
    private sealed record Alternative(bool Possible, string Proposal, string Scope);

    private async Task<LightIssue[]> ReconcileAsync(LightProduction state, LightScene[] scenes,
        IReadOnlyList<LightReading> readings, IReadOnlyList<int> starts, LightIssue[] reports, object constraints, CancellationToken token)
    {
        var bound = scenes.Where(s => LightCue.During(state, s.Start, s.End).Length != 0).ToArray();
        var timeline = bound.Select(s => new { s.Index, s.Start, s.End,
            decisions = LightCue.During(state, s.Start, s.End) }).ToArray();
        if (timeline.Length == 0 && reports.Length == 0) return [];
        var fingerprint = Protocol.Hash(new { state.Source, scenes, state.Cues, constraints, reports, Inspect, InspectLyrics, DecisionCostume, CheckEarlierMove, InspectObject, RouteClaim, ReplayCheck, CameraOverlap, starts,
            state.Wardrobe, readings = readings.Select(r => r.Summary) });
        if (state.Inspection?.Fingerprint == fingerprint) return state.Inspection.Issues;
        var issues = new List<LightIssue>();
        foreach (var scene in bound)
        {
            var key = Protocol.Hash(LightCue.During(state, scene.Start, scene.End));
            if (state.Issues.Any(i => i.Index == scene.Index && i.Accepted && i.Decision == key) &&
                Unchanged(scene.Index)) continue;
            if (await CheckDecisionAsync(state, scene, token) is { } fault)
                issues.Add(fault with { Decision = key });
        }
        bool Unchanged(int i) => state.Scenes.Length == scenes.Length &&
            Protocol.Hash(state.Scenes[i - 1]) == Protocol.Hash(scenes[i - 1]);
        reports = await IndependentClaimsAsync(state, bound, reports, token);
        var exceptions = state.Issues.Where(x => x.Accepted && SameReviewedPair(state, scenes, x)).ToArray();
        if (readings.Count == 1 && bound.Length == 0 && !reports.Any(r =>
                exceptions.Any(e => e.Index == r.Index && e.Earlier == r.Earlier)) &&
            reports.All(i => LightRevisionPolicy.Scope(i.Proposal, i.Scope) != "structure"))
        {
            var values = await ExplainAsync(reports.SelectMany(i => new[] { i.Problem, i.Proposal }).ToArray(), token);
            issues.AddRange(reports.Select((i, n) => i with { Problem = values[2 * n], Proposal = values[2 * n + 1] }));
        }
        else
        {
            // Review one disputed point at a time. Context may help explain a shot but
            // an action in a different window must not be assigned to this one.
            foreach (int i in reports.Select(r => r.Index).Distinct().Order())
            {
                var claims = reports.Where(r => r.Index == i).ToArray();
                var needed = claims.Select(r => r.Earlier).Where(n => n > 0).Append(i).ToHashSet();
                var evidence = scenes.Where(s => needed.Contains(s.Index)).ToArray();
                var earlierIndices = needed.Where(n => n < i).Append(0).Order().ToArray();
                var row = Obj(("earlier", new { type = "integer", @enum = earlierIndices }),
                    ("scope", Choice("shot", "camera", "opening", "requirements", "structure")),
                    ("problem", Text(4, 440)), ("proposal", Text(4, 430)));
                string key = FormattableString.Invariant($"s{i:D4}");
                bool route = timeline.Length > 0;
                var check = Obj(("verdict", route ? Choice("clear", "lyric", "conflict") : Choice("clear", "conflict")),
                    ("issues", new { type = "array", items = row, maxItems = 3 }));
                var query = Encode(new
                {
                    constraints, timeline,
                    checkedAtLyrics = bound.Select(b => new { b.Index, corrections = issues
                        .Where(x => x.Decision != null && x.Index == b.Index).Select(x => new { x.Problem, x.Proposal }).ToArray() }),
                    targets = new[] { new { key, index = i } }, reports = claims,
                    exceptions = exceptions.Where(x => x.Index == i && earlierIndices.Contains(x.Earlier)),
                    sequence = readings.Select(r => r.Summary), actual = evidence,
                    wardrobeTimeline = (state.Wardrobe ?? []).SelectMany(w => w.Changes.Select(m => new
                    {
                        w.Card, w.Item, m.Motion, m.After,
                        shot = scenes.FirstOrDefault(s => s.Start <= m.At / 24d && m.At / 24d < s.End)?.Index
                    })),
                    wardrobe = evidence.Select(s => new { s.Index, items = LightWardrobe.In(state, s.Start, s.End).Select(w => w.Direction()) }),
                    context = scenes.Where(s => !needed.Contains(s.Index) && (needed.Contains(s.Index - 1)
                        || needed.Contains(s.Index + 1))).Select(s => new { s.Index, s.Lyrics, s.Action, s.Result, s.Camera })
                });
                var (result, _) = await Ask(Inspect, query, Obj((key, check)), 940, LightRules.SequenceReview, raw =>
                {
                    var response = Read<Dictionary<string, Inspection>>(raw);
                    if (!response.TryGetValue(key, out var answer) || answer?.Issues is null) throw Invalid();
                    if (answer.Verdict == "clear" || route && answer.Verdict == "lyric") return Array.Empty<LightIssue>();
                    if (answer.Verdict != "conflict" || answer.Issues.Length == 0) throw Invalid();
                    var problems = new List<LightIssue>();
                    foreach (var x in answer.Issues)
                    {
                        if (x == null || x.Earlier < 0 || x.Earlier >= i ||
                            x.Scope is not ("shot" or "camera" or "opening" or "structure" or "requirements") ||
                            string.IsNullOrWhiteSpace(x.Problem) || string.IsNullOrWhiteSpace(x.Proposal)) throw Invalid();
                        if (!earlierIndices.Contains(x.Earlier)) continue;
                        if (route && LightRevisionPolicy.MovesTimedShot(i, x.Earlier, x.Proposal,
                            timeline.Select(t => t.Index))) continue;
                        problems.Add(new(i, x.Earlier, x.Problem, x.Proposal, Scope: x.Scope));
                    }
                    return problems.ToArray();
                }, token);
                var localized = await ExplainAsync(result.SelectMany(x => new[] { x.Problem, x.Proposal }).ToArray(), token);
                var remaining = result.Select((x, n) => x with { Problem = localized[2 * n], Proposal = localized[2 * n + 1] })
                    .Where(x => !route || !LightRevisionPolicy.MovesTimedShot(i, x.Earlier, x.Proposal, timeline.Select(t => t.Index)))
                    .ToArray();
                issues.AddRange(remaining);
                if (remaining.Length == 0 && await RecheckBeatAsync(state, scenes, i, claims, token) is { } replay)
                    issues.Add(replay);
            }
        }

        var ready = new List<LightIssue>();
        foreach (var issue in issues.Distinct().OrderBy(i => i.Index))
        {
            var scene = scenes[issue.Index - 1];
            var prior = state.Issues.FirstOrDefault(i => !i.Accepted && i.Index == issue.Index &&
                i.Earlier == issue.Earlier && i.Scope == issue.Scope && i.Proposal == issue.Proposal &&
                i.Problem == issue.Problem && i.Decision == issue.Decision && LightRevisionPolicy.Ready(scene, i));
            ready.Add(prior ?? await PrepareRepairAsync(state, scene, issue, token));
        }
        token.ThrowIfCancellationRequested();
        await ResolveCameraOverlapAsync(state, scenes, readings, starts, ready, token);
        state.Inspection = new(fingerprint, ready.ToArray());
        return state.Inspection.Issues;
    }

    private async Task<LightIssue> PrepareRepairAsync(LightProduction state, LightScene scene, LightIssue issue,
        CancellationToken token)
    {
        var frame = FrameAt(state, state.Board!.Analysis.Slots[scene.Index - 1]);
        var scope = LightRevisionPolicy.Scope(issue.Proposal, issue.Scope);
        var edit = await IdentifyAsync(state, frame, scene, issue.Proposal, scope, token);
        if (edit.Scope == "structure")
        {
            var (alternative, _) = await Ask("""
                Can you fix the specific conflict and preserve the author's decision by changing the existing
                shot's action or camera alone? The start and end times, required events and adjacent shots are
                immutable. If possible supply a single concrete proposal in authorLanguage, without discussing
                recutting. Use ONE short sentence without technical terms. If the required moment belongs
                to a different shot or the issue is about the timeline of a binding, do not repeat it here.
                Otherwise set possible false and explain why. Never claim an impossible change is local.
                """, Encode(new { draft.Intent, draft.Story, issue, scene, authorLanguage = Language,
                    required = Required.Where(e => scene.EventIds.Contains(e.Id)),
                    bindings = LightCue.During(state, scene.Start, scene.End) }),
                Obj(("possible", new { type = "boolean" }), ("proposal", Text(4, 430)), ("scope", Choice("shot", "camera"))),
                380, LightRules.SequenceReview, raw =>
                {
                    var answer = Read<Alternative>(raw);
                    return answer.Scope is "shot" or "camera" && !string.IsNullOrWhiteSpace(answer.Proposal)
                        ? answer : throw Invalid();
                }, token);
            if (!alternative.Possible || alternative.Proposal.Trim().ToLowerInvariant() is "true" or "false")
                return issue with { Scope = "structure", Repair = null };
            var wording = (await ExplainAsync([alternative.Proposal], token))[0];
            issue = issue with { Proposal = wording };
            edit = await IdentifyAsync(state, frame, scene, wording, LightRevisionPolicy.Scope(wording, alternative.Scope), token);
        }
        if (issue.Decision != null && issue.Scope == "shot" && edit.Scope is "cast" or "camera") edit = new("shot");
        var result = issue with { Scope = edit.Scope, Repair = null };
        if (edit.Scope is "requirements" or "structure") return result;
        return result with { Repair = new(edit.Scope, edit.Fact, edit.Value, LightRevisionPolicy.Stamp(scene, result)) };
    }

    // Re-check pre-existing scripts on demand. Don't rewrite an author's scenes to
    // upgrade a review. All mutations stay on the copy until the checks succeed.
    internal async Task RecheckAsync(CancellationToken token)
    {
        var initial = draft.Production;
        if (initial.Script is not { } script || initial.Board is null || initial.Scenes.Length == 0 ||
            initial.Source != await SourceAsync(token)) throw Mismatch();
        await script.ValidateAsync(attempt, store, token);
        var commands = await CompileAsync(attempt, store, script, token);
        if (!commands.SequenceEqual(initial.Scenes.Select(s => s.Prompt))) throw Mismatch();
        var copy = initial with { Inspection = null };
        await BindCuesAsync(copy, SongClipVisualProtocol.Source(attempt), token);
        report(.79, l("LightPro.Director.Sequence"));
        await ReviewAsync(copy, copy.Scenes, token);
        token.ThrowIfCancellationRequested();
        if (draft.Production != initial || initial.Source != await SourceAsync(token)) throw Mismatch();
        draft.Revoke();
        draft.Production = copy;
        draft.Record("scene.rechecked", Encode(new { copy.Cues, copy.Issues }));
        save();
    }
}
