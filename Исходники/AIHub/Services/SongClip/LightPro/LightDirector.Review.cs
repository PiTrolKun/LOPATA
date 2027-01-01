using System.IO;
using System.Text.Json;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;
using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    private sealed record Reading(string Summary, LightIssue[] Issues);
    private const string Review = """
        Independently reread these finished shots in chronological order against the approved story, author
        constraints and actual H3 commands. Check each required action and its outcome in its assigned window.
        Track participants, object location and ownership, vocal hand-offs, causes and consequences across
        cuts. Distinguish a changed view from a second start, and intentional repeats, parallel events or
        flashbacks from accidental resets. Check the lead-in to important events and the actual final image.
        Separate explicit answers from options in questions and from stylistic suggestions. Treat the author's
        latest explicit correction as authoritative. Respect accepted story exceptions. Track who exists from
        the start, who is made or introduced
        later, who is meant to stay in the background. Check the first appearance and each transformation against
        that subject's card. Do not assign one character's materials, outfit, features or scale to another.
        Compare the visible layers, fastenings, material, fit and authorized changes with wardrobe and acceptedDetails
        in every actual prompt. Check the first view after each cut, new angle or manual revision. A held position
        is not a repeated motion. A small shift must not become a costume swap. Do not expose a concealed layer.
        Check that visible identities have the right pictures, the camera agrees with the action, the command
        does not forbid a visible singer, and opening facts do not undo later reactions or prior outcomes.
        Report ONLY concrete conflicts at numbered shots in the requested range. Never rewrite a scene.
        A binding must be fulfilled at that specific lyric, even if a similar interaction occurs earlier.
        The exact order of the numbered lyrics wins over a general narrative, summary or expectation.
        An undated general camera motif is not mandatory in every single shot. Never invent a repeat.
        Check which of two separate objects is the target of the gesture, not just what appears in the set.
        For each issue give the shot index, earlier shot number (0 if none), a short quote or precise fragment,
        violated decision and consequence in problem, and ONE actionable local proposal. Use [] if sound.
        Scope shot changes only this shot's staging and result. Camera changes only framing, motion and focus.
        Opening fixes one inherited fact at this shot's start. State exactly whose property and its new value.
        Never merge, split, delete, reorder or retime shots. Fix repetition by advancing the action or camera
        from the previous view in the existing shot. If only recutting can help, use scope structure.
        Report an obsolete mandatory outcome ONCE, at its assigned shot with scope requirements. Do not
        suggest changing the card by rewriting another shot or report a stale requirement in every section.
        Summarize the resulting action, critical state changes with shot numbers and unresolved consequences.
        Write for the author in authorLanguage. Use plain words instead of field names and internal codes.
        Explain the conflict and proposed change in that language, even when citing the English command.
        """;

    private async Task<LightReading> ReadRangeAsync(LightProduction state, string input, int from, int to, CancellationToken token)
    {
        string fingerprint = Protocol.Hash(new { state.Source, input, review = Review });
        if (state.Readings.FirstOrDefault(x => x.Fingerprint == fingerprint) is { } known) return known;
        var issue = Obj(("index", Number(from, to)), ("earlier", Number(0, Math.Max(0, to - 1))),
            ("scope", Choice("shot", "camera", "opening", "requirements", "structure")),
            ("problem", Text(6, 300)), ("proposal", Text(5, 270)));
        var (reading, _) = await Ask(Review + $"\nWrite every problem and proposal in {Language}.", input,
            Obj(("summary", Text(8, 460)), ("issues", new { type = "array", items = issue, maxItems = 4 })),
            1250, LightRules.SequenceReview, raw =>
            {
                var response = Read<Reading>(raw);
                if (string.IsNullOrWhiteSpace(response.Summary) || response.Issues.Any(x => x is null
                    || x.Index < from || x.Index > to || x.Earlier < 0 || x.Earlier >= x.Index || x.Accepted
                    || x.Repair != null || x.Decision != null || x.Scope is not ("shot" or "camera" or "opening" or "requirements" or "structure")
                    || string.IsNullOrWhiteSpace(x.Problem) || string.IsNullOrWhiteSpace(x.Proposal))) throw Invalid();
                return response;
            }, token);
        // These are intermediate reports. Localize only the findings that survive reconciliation.
        var page = new LightReading(fingerprint, reading.Summary, reading.Issues);
        state.Readings = [.. state.Readings, page];
        if (ReferenceEquals(state, draft.Production)) save();
        return page;
    }

    internal async Task ReviewAsync(LightProduction state, LightScene[] scenes, CancellationToken token)
    {
        var completed = new List<LightReading>();
        var starts = new List<int>();
        var constraints = new
        {
            draft.Intent, draft.Story, draft.Correction, standingVocalFraming = draft.VocalPolicy?.Instruction, materialCorrection = Materials.Correction,
            acceptedStoryExceptions = draft.Warnings.Where(w => w.Accepted).Select(w => new { w.Fragment, w.Reason }),
            bindings = scenes.Select(s => new { s.Index, s.Start, s.End, decisions = LightCue.During(state, s.Start, s.End) })
                .Where(x => x.decisions.Length > 0), acceptedDetails = draft.Resolutions, answers = draft.Decisions.Select(d => new { d.Topic, d.Answer, d.Delegated }),
            cards = Materials.Cards.Where(c => !c.Empty).Select(c => new { c.Name, c.Role, c.Description, c.Keep, c.Target, layers = c.Wardrobe.Select(v => v.ForDirector()) }),
            authorLanguage = Language
        };
        object Span(LightScene s) => new { s.Index, s.Action, s.Result, s.Cast, s.Camera, s.EventIds };
        var required = Scheduled(state).Select(e => new { e.Id, e.Card, e.Action, e.Result, e.Start, e.End,
            shots = scenes.Where(s => s.EventIds.Contains(e.Id)).Select(s => s.Index).ToArray() }).ToArray();
        int offset = 0;
        while (offset < scenes.Length)
        {
            token.ThrowIfCancellationRequested();
            report(.73 + .24 * offset / scenes.Length, $"{l("LightPro.Director.Review")} · {offset + 1}/{scenes.Length}");
            var result = await Page(Math.Min(6, scenes.Length - offset), async count =>
            {
                int stop = offset + count;
                var section = scenes[offset..stop];
                var before = FrameAt(state, state.Board!.Analysis.Slots[offset]).Context.State;
                var data = Encode(new
                {
                    constraints, from = offset + 1, to = stop, total = scenes.Length,
                    required = required.Where(e => e.shots.Any(n => n > offset && n <= stop)),
                    preceding = scenes.Take(offset).TakeLast(2).Select(Span), before,
                    wardrobe = section.Select(s => new { s.Index, items = FrameAt(state, state.Board!.Analysis.Slots[s.Index - 1]).Clothing })
                        .Where(x => x.items.Length > 0),
                    section, following = scenes.Skip(stop).Take(2).Select(Span)
                });
                return (Page: await ReadRangeAsync(state, data, offset + 1, stop, token), Stop: stop);
            });
            starts.Add(offset + 1);
            completed.Add(result.Page);
            offset = result.Stop;
        }
        if (completed.Count > 1)
        {
            report(.97, l("LightPro.Director.Sequence"));
            completed.Add(await Page(2, detail =>
            {
                var data = Encode(new { constraints,
                    task = "Check the entire arc across sections. Look for long-range contradictions and the ending.",
                    from = 1, to = scenes.Length, required, sequence = completed.Select(p => p.Summary),
                    appearances = scenes.Where(s => s.Cast.Length > 0).GroupBy(s => s.Cast)
                        .Select(g => new { cast = g.Key, shots = g.Select(s => s.Index) }),
                    state.Openings, changes = detail == 1 ? null : state.Board!.Analysis.Slots.Select(slot =>
                        new { slot.Index, facts = FrameAt(state, slot).Context.Phases.SelectMany(p => p.Changes).ToArray() })
                        .Where(x => x.facts.Length > 0)
                });
                return ReadRangeAsync(state, data, 1, scenes.Length, token);
            }));
        }
        var reports = completed.SelectMany(r => r.Issues).Select(i =>
        {
            var scope = LightRevisionPolicy.Scope(i.Proposal, i.Scope);
            if (scope == "requirements" && required.FirstOrDefault() is { } first
                && !required.Any(e => e.shots.Contains(i.Index)) && required.Length == 1
                && first.shots.FirstOrDefault() is > 0 and var target)
                return i with { Index = target, Earlier = 0, Scope = scope };
            return i with { Scope = scope };
        }).Distinct().ToArray();
        var checkedIssues = await ReconcileAsync(state, scenes, completed, starts, reports, constraints, token);
        state.Issues = MergeReviewIssues(state, scenes, checkedIssues);
        state.Readings = completed.ToArray();
    }

    private static bool SameReviewedPair(LightProduction previous, LightScene[] current, LightIssue issue)
    {
        bool Same(int index) => index > 0 && index <= current.Length && index <= previous.Scenes.Length &&
            Protocol.Hash(previous.Scenes[index - 1]) == Protocol.Hash(current[index - 1]);
        return Same(issue.Index) && (issue.Earlier == 0 || Same(issue.Earlier));
    }

    internal static LightIssue[] MergeReviewIssues(LightProduction previous, LightScene[] current, LightIssue[] findings)
    {
        var kept = previous.Issues.Where(i => i.Accepted && SameReviewedPair(previous, current, i)).ToArray();
        static bool SameIssue(LightIssue a, LightIssue b)
        {
            if (a.Index != b.Index || a.Earlier != b.Earlier || a.Scope != b.Scope || a.Decision != b.Decision)
                return false;
            // A rephrased suggestion is not a new problem. Only a specific, typed target can
            // identify a paraphrased problem safely. Never waive all warnings on a cut.
            if (!LightRevisionPolicy.Changed(a.Problem, b.Problem) &&
                !LightRevisionPolicy.Changed(a.Proposal, b.Proposal)) return true;
            if (a.Decision is { Length: > 0 }) return true;
            return a.Repair is { Scope: "opening", Fact: > 0 } left &&
                b.Repair is { Scope: "opening" } right && left.Fact == right.Fact && left.Value == right.Value;
        }
        // Earlier versions could cache a proposed repair with Accepted=true. A cache entry
        // must never grant an exception on a changed shot or a different transition.
        return kept.Concat(findings.Where(i => !kept.Any(k => SameIssue(k, i)))
            .Select(i => i.Accepted ? i with { Accepted = false } : i)).OrderBy(i => i.Index).ToArray();
    }

    internal void AcceptIssue(int index, LightIssue? selected = null)
    {
        var state = draft.Production;
        if (state.Script is null || state.Issues.FirstOrDefault(i => i.Index == index && !i.Accepted &&
            (selected == null || i == selected)) is not { } issue)
            throw Mismatch();
        if (issue.Index < 1 || issue.Index > state.Scenes.Length || issue.Earlier < 0 || issue.Earlier >= issue.Index)
            throw Mismatch();
        state.Issues = state.Issues.Select(i => i == issue ? i with { Accepted = true } : i).ToArray();
        draft.Record("scene.exception", JsonSerializer.Serialize(new
        {
            issue.Index, issue.Earlier, issue.Problem, issue.Proposal, issue.Scope, issue.Decision, issue.Repair,
            Accepted = true, SceneHash = Protocol.Hash(state.Scenes[issue.Index - 1]),
            EarlierHash = issue.Earlier == 0 ? null : Protocol.Hash(state.Scenes[issue.Earlier - 1])
        }));
        save();
    }

    internal async Task ReviseAsync(int index, string change, CancellationToken token)
    {
        var original = draft.Production;
        if (original.Script is null || original.Board is null || index < 1 || index > original.Scenes.Length
            || original.Source != await SourceAsync(token)) throw Mismatch();
        // Keep the accepted script intact on cancellation, validation failure or an interrupted repair.
        draft.Revoke();
        var (revised, scope) = await RevisedCutAsync(original, index, change, token);
        await FinishAsync(revised, SongClipVisualProtocol.Source(attempt), token);
        await VerifyRevisionAsync(original, revised, index, change, scope, token);
        token.ThrowIfCancellationRequested();
        revised.UserEdits = [.. original.UserEdits.Append(index).Distinct()];
        draft.Record("scene.revised", JsonSerializer.Serialize(new { index, change, scope, before = original.Scenes[index - 1],
            updated = revised.Scenes.Where(s => s.Prompt != original.Scenes[s.Index - 1].Prompt).Select(s => s.Index) }));
        draft.Production = revised;
        save();
        report(1, l("LightPro.Director.Ready"));
    }

    internal async Task<(LightProduction Candidate, string Scope)> RevisedCutAsync(LightProduction original,
        int index, string change, CancellationToken token)
    {
        var revised = original with { Script = null, Cameras = [.. original.Cameras] };
        var slot = (original.Board ?? throw Mismatch()).Analysis.Slots[index - 1];
        var frame = FrameAt(original, slot);
        report(.15, l("LightPro.Director.Stage"));
        var edit = await EditTargetAsync(original, frame, change, token);
        if (edit.Scope == "requirements") throw new InvalidDataException("LightPro.Director.RequirementEdit");
        if (edit.Scope == "structure") throw new InvalidDataException("LightPro.Director.FixedCuts");
        if (edit.Scope == "opening") SetOpening(revised, frame, edit);
        else
        {
            if (edit.Scope != "camera")
            {
                var prior = original.Board.Entries.Take(frame.Context.Phases[0].Source - 1).Select(e => e.Note).ToArray();
                var outcomes = frame.Context.Phases.SelectMany(p => p.Changes).ToArray();
                var request = new
                {
                    task = "Revise only this shot. Apply the local request, or give a different staging when it is empty. " +
                        "Preserve existing pictured identities, independent choices and durable outcomes unless explicitly changed. " +
                        "The opening facts here supersede older priorState values.",
                    current = original.Scenes[index - 1], correction = change, before = frame.Context.State,
                    frame.Photos, frame.Actors, frame.Clothing, outcomes,
                    following = original.Scenes.Skip(index).Take(2).Select(s => new { s.Action, s.Result, s.Cast })
                };
                var shots = (original.Script ?? throw Mismatch()).Plan.Shots;
                var cue = new Cue(frame.Key, slot.StartSeconds, slot.EndSeconds, shots[index - 1].LyricAnchors, frame.Events,
                    LightRevisionPolicy.RestoresDecision(original, original.Scenes[index - 1], change));
                var replacement = await DirectAsync(revised, [cue], prior, request,
                    Pictures.Any(p => p.Kind == "performer") && !shots.Any(s => s.Index != index && s.PerformerVisible), token);
                Replace(revised, slot, edit.Scope == "cast" ? replacement[0] :
                    PreserveContinuity(replacement[0], frame.Photos, frame.Actors, outcomes, Pictures));
            }
            report(.52, l("LightPro.Director.Camera"));
            revised.Cameras[index - 1] = (await PhotographAsync(revised, [FrameAt(revised, slot)], token, change))[0];
        }
        return (revised, edit.Scope);
    }

    // A cut may cross a note. Keep the fragments on either side, with the old outcome and
    // deltas only on the piece that actually completes the action. The musical clock stays fixed.
    internal static void Replace(LightProduction state, SongClipMontageSlot slot, LightBeat replacement)
    {
        var board = state.Board ?? throw Mismatch();
        int begin = Board.Snap(slot.StartSeconds), total = Board.TotalFrames(board.Analysis);
        int end = slot.Index == board.Analysis.Slots.Length ? total : Board.Snap(slot.EndSeconds);
        var entries = new List<Board.Entry>();
        var beats = new List<LightBeat>();
        void Add(int frame, int shot, LightBeat beat)
        {
            entries.Add(new(frame, shot, beat.Note));
            beats.Add(beat);
        }
        bool inserted = false;
        for (int i = 0; i < board.Entries.Length; i++)
        {
            var entry = board.Entries[i];
            int next = i + 1 < board.Entries.Length ? board.Entries[i + 1].StartFrame : total;
            var old = state.Beats[i];
            if (next <= begin) { Add(entry.StartFrame, entry.Slot, old); continue; }
            if (!inserted)
            {
                if (entry.StartFrame < begin)
                    Add(entry.StartFrame, entry.Slot, old with { Unfinished = true,
                        Note = old.Note with { Result = "The action is still underway.", Changes = [] } });
                Add(begin, slot.Index, replacement);
                inserted = true;
            }
            if (entry.StartFrame >= end) Add(entry.StartFrame, entry.Slot, old);
            else if (next > end) Add(end, slot.Index + 1, old with { Continued = true });
        }
        state.Beats = beats.ToArray();
        state.Board = board with { Entries = entries.ToArray() };
        state.Board.Validate(board.Analysis);
    }
}
