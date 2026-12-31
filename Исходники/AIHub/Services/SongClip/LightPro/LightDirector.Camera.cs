using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;
using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    internal static LightSpan[] Slice(LightProMaterials materials, double start, double end)
    {
        if (materials.Instrumental) return [new() { Start = 0, End = end - start, Confirmed = true }];
        var spans = materials.Spans.Where(x => x.Start < end && x.End > start).ToArray();
        var edges = spans.SelectMany(x => new[] { x.Start, x.End }).Where(t => t > start && t < end)
            .Append(start).Append(end).Distinct().Order().ToArray();
        var slices = new List<LightSpan>();
        for (int i = 1; i < edges.Length; i++)
        {
            double from = edges[i - 1], to = edges[i];
            var active = spans.Where(s => s.Start < to && s.End > from).ToArray();
            var parts = active.SelectMany(s => s.Parts).Distinct().Order().ToArray();
            var confirmed = active.Length > 0 && active.All(s => s.Confirmed);
            if (slices.LastOrDefault() is { } prior && prior.Confirmed == confirmed && prior.Parts.SequenceEqual(parts))
                slices[^1] = prior with { End = to - start };
            else slices.Add(new() { Start = from - start, End = to - start, Parts = parts, Confirmed = confirmed });
        }
        return slices.ToArray();
    }
    private LightSpan[] Vocals(double start, double end) => Slice(Materials, start, end);

    private const string AssignedVoice = "Follow the audible vocal only at ";
    private const string VocalPause = "Lips stay relaxed and closed throughout this instrumental passage.";
    internal const string DescribedCast = "The following performers appear as described in words. ";
    internal static string VoiceMode(string prompt) => prompt.Contains(AssignedVoice, StringComparison.Ordinal) ? "directed"
        : prompt.EndsWith(VocalPause, StringComparison.Ordinal) ? "silent" : "soundtrack";
    private static string Subject(int number) => FormattableString.Invariant($"<Subject {number}>");
    internal static string VoiceText(LightProMaterials materials, SongClipReference[] pictures, int[] visible,
        LightSpan[] intervals, LightActor[]? described = null)
    {
        var singers = visible.Where(i => pictures[i - 1].Kind == "performer").ToArray();
        described ??= [];
        if (singers.Length == 0 && described.Length == 0) return "";
        if (intervals.Length > 0 && intervals.All(s => s.Confirmed && s.Parts.Length == 0)) return VocalPause;

        var cues = new List<string>();
        foreach (var span in intervals.Where(s => s.Confirmed && s.Parts.Length > 0))
        {
            var active = materials.Cards.Where(c => c.Parts.Intersect(span.Parts).Any())
                .SelectMany(c => c.Files).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var subjects = singers.Where(i => active.Contains(pictures[i - 1].File))
                .DistinctBy(i => pictures[i - 1].Direction?.EntityId ?? pictures[i - 1].File).Select(Subject)
                .Concat(described.Where(a => materials.Cards[a.Card - 1].Parts.Intersect(span.Parts).Any())
                    .Select(a => a.Description.TrimEnd('.', ' '))).ToArray();
            if (subjects.Length > 0)
                cues.Add(FormattableString.Invariant($"{span.Start:0.0000} to {span.End:0.0000} seconds for {string.Join(" and ", subjects)}"));
        }
        return cues.Count == 0 ? "Keep the voices on the soundtrack. No mouth movements are assigned."
            : AssignedVoice + string.Join(", ", cues) +
                ". Show the indicated vocalist singing with clear, natural mouth articulation in sync with each audible syllable. " +
                "Only the listed vocalists sing during their intervals.";
    }

    private sealed record Frame(SongClipMontageSlot Slot, SongClipScoreContext Context, LightBeat[] Beats)
    {
        public int[] Photos { get; init; } = Beats[0].Photos;
        public string[] Clothing { get; init; } = [];
        public string VocalView { get; init; } = "";
        public string Vocalists { get; init; } = "";
        public string VocalNames { get; init; } = "";
        public LightActor[] Actors => Beats[0].Actors;
        public string[] Events => Beats.SelectMany(b => b.EventIds).Distinct().ToArray();
        public string Key => "s" + Slot.Index.ToString("D4", CultureInfo.InvariantCulture);
    }
    private Frame FrameAt(LightProduction state, SongClipMontageSlot slot)
    {
        var board = state.Board ?? throw Mismatch();
        var context = SongClipScoreMemory.For(board, slot);
        context = WithOpeningChanges(state, slot, context);
        // Expressions and gestures may establish the next cut, including an explicit
        // correction, but must not linger for the song like costume or location changes.
        var startFrame = Board.Snap(slot.StartSeconds);
        context = context with { State = context.State.Where(f =>
            f.AtFrame >= startFrame || !Transient(f.Property)).ToArray() };
        var beats = context.Phases.Select(p => state.Beats[p.Source - 1]).ToArray();
        if (beats.Any(b => !b.Photos.SequenceEqual(beats[0].Photos))) throw Mismatch();
        var phases = context.Phases.Select((p, i) => p with
        {
            Continuation = p.Continuation || beats[i].Continued,
            Completes = p.Completes && !beats[i].Unfinished,
            Result = beats[i].Unfinished ? "" : p.Result
        }).ToArray();
        return WithWardrobe(state, WithVocalists(new(slot, context with { Phases = phases }, beats)));
    }

    private const string Operator = """
        Photograph the supplied music-video actions without changing them, the assigned pictures, location,
        cast, physical consequences, direction of travel or approved camera wishes. Return a motion sentence
        for one feasible camera path and a focus sentence naming one concrete visible detail, each in natural
        English, 4 to 18 words. No inferred singing, captions, hidden subjects, tags, editing or internal cuts.
        When a timed vocal is listed, keep the assigned performer's mouth clearly visible during the indicated
        interval if compatible with the action. A nonempty vocalView is compulsory for the named vocalists.
        For background, use a layered composition. For closer, frame the vocalist more closely.
        Keep story actions in the same frame and vocalFace true for these views. When vocalFace is true explicitly mention the visible face
        or lips in motion or focus. Set vocalFace true for this view, false for inserts, hands,
        rear views, covered mouths, distant silhouettes or no assigned vocal. Never force a face into a cutaway.
        Honor the author's explicit view and real interaction target in each binding's evidence. Use the
        camera angle requested there. Keep lookalikes in the background photograph distinct from the target.
        Show the correct physical details in motion and focus.
        Follow clothing for this shot exactly. A new view never causes a new garment or another movement.
        Preserve the card's clothing, materials and scale. Do not invent a prop, garment, action or emotion in focus.
        A deliberate fixed view is allowed. A continued move must not restart. Preserve screen direction and
        eyelines across the previous cut. Choose fresh on a change of visible subjects or world. Choose match
        for a related angle and continue for the same uninterrupted view. A move crossing a boundary needs
        continue and must pick up at the previous endpoint, never reset to its beginning. Compare the preceding
        cast, location and motion even for the first shot of this group. Provide a concise description of the camera
        and sharp detail in summary in authorLanguage.
        """;
    // The operator sometimes substitutes closed mittens even when wardrobe
    // explicitly specifies open fingers. Leave mixed or ambiguous costumes alone.
    internal static LightCamera MatchHandwear(LightCamera camera, string[] clothing)
    {
        const RegexOptions flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        const string closed = @"\bmitten(s?)\b";
        if (!Regex.IsMatch(camera.Motion + " " + camera.Focus, closed, flags)
            || clothing.Any(t => Regex.IsMatch(t, closed, flags))
            || !clothing.Any(t => Regex.IsMatch(t, @"\bfingerless (?:gloves?|mitts?)\b", flags)))
            return camera;
        static string Match(string value) => Regex.Replace(value, @"\b(?:fingerless )?mitten(s?)\b",
            m => "fingerless glove" + m.Groups[1].Value, flags);
        var motion = Match(camera.Motion);
        var focus = Match(camera.Focus);
        return camera with { Motion = motion, Focus = focus,
            Summary = Regex.IsMatch(camera.Summary, @"\b(?:вареж\w*|mittens?)\b", flags)
                ? motion + " " + focus : camera.Summary };
    }

    private async Task<LightCamera[]> PhotographAsync(LightProduction state, Frame[] page, CancellationToken token,
        string? correction = null)
    {
        var item = Obj(("transition", Choice("fresh", "match", "continue")), ("shotSize", Choice(Protocol.ShotSizes)),
            ("cameraAngle", Choice(Protocol.CameraAngles)), ("motion", Text(8, 260)), ("focus", Text(8, 260)),
            ("summary", Text(6, 300)), ("vocalFace", new { type = "boolean" }));
        var before = state.Board!.Analysis.Slots.Take(page[0].Slot.Index - 1).TakeLast(2)
            .Select(s => FrameAt(state, s));
        var files = page.SelectMany(f => f.Photos).Select(n => Pictures[n - 1].File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (cameras, _) = await Ask(Operator, Encode(new
        {
            intent = state.StoryClock?.Reminder ?? draft.Intent, state.Style, authorLanguage = Language, draft.Vertical, correction,
            previous = before.Select(f => new { f.Photos, f.Actors, endpoint = f.Context.Phases.Last().Result,
                camera = state.Cameras[f.Slot.Index - 1] }),
            cards = Materials.Cards.Where(c => c.Files.Any(files.Contains)).Select(c => new { c.Name, c.Description, c.Keep, c.Target }),
            pictures = state.Roles.Where(p => page.Any(f => f.Photos.Contains(p.Index))),
            shots = page.Select(f => new { f.Key, f.Slot.DurationSeconds, f.Photos, f.Actors, f.VocalView, f.VocalNames, f.Clothing, f.Beats[0].Note.Medium,
                bindings = LightCue.During(state, f.Slot.StartSeconds, f.Slot.EndSeconds),
                actions = f.Context.Phases.Select(p => new { p.Action, p.Result, p.Continuation, p.Frame }),
                timedVocal = VoiceText(Materials, Pictures, f.Photos, Vocals(f.Slot.StartSeconds, f.Slot.EndSeconds), f.Actors) })
        }), Obj(page.Select(f => (f.Key, item)).ToArray()), 110 + page.Length * 190, LightRules.Camera, raw =>
        {
            var answer = Read<Dictionary<string, LightCamera>>(raw);
            return page.Select(f =>
            {
                if (!answer.TryGetValue(f.Key, out var c) || c is null || string.IsNullOrWhiteSpace(c.Summary)
                    || c.Transition is not ("fresh" or "continue" or "match") || !Protocol.ShotSizes.Contains(c.ShotSize)
                    || !Protocol.CameraAngles.Contains(c.CameraAngle)) throw Invalid();
                c = MatchHandwear(c with { Motion = UntimedAction(c.Motion), Focus = UntimedAction(c.Focus) }, f.Clothing);
                foreach (string value in new[] { c.Motion, c.Focus })
                {
                    SongClipVisualProtocol.ValidatePromptText(value, 260);
                    if (Regex.Matches(value, @"\b[a-zA-Z]+\b").Count < 4 || !EnglishText(value)) throw Invalid();
                }
                return c with { VocalFace = c.VocalFace == true && FramesFace(c) };
            }).ToArray();
        }, token);
        var summaries = await ExplainAsync(cameras.Select(c => c.Summary).ToArray(), token);
        return cameras.Select((c, i) => VocalCamera(page[i], c with { Summary = summaries[i] })).ToArray();
    }

    internal static bool FramesFace(LightCamera camera)
    {
        var view = camera.Motion + " " + camera.Focus;
        return !SongClipScoreRender.HidesMouth(view) && Regex.IsMatch(view,
            @"\b(?:faces?|facial|lips?|mouth|smil(?:e|es|ing)|expressions?|portrait)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private async Task CameraAsync(LightProduction state, CancellationToken token)
    {
        var slots = state.Board!.Analysis.Slots;
        while (state.Cameras.Length < slots.Length)
        {
            int from = state.Cameras.Length;
            report(.48 + .20 * from / slots.Length, $"{l("LightPro.Director.Camera")} · {from + 1}/{slots.Length}");
            var result = await Page(Math.Min(6, slots.Length - from), size =>
                PhotographAsync(state, slots.Skip(from).Take(size).Select(slot => FrameAt(state, slot)).ToArray(), token));
            state.Cameras = [.. state.Cameras, .. result];
            save();
        }
    }

    internal static string Transition(SongClipMontageShot? prior, SongClipMontageShot shot) =>
        prior is null || !Protocol.CanContinue(prior, shot) ? "fresh"
        : shot.Transition == "continue" && (shot.CameraAngle != prior.CameraAngle || shot.ShotSize != prior.ShotSize)
            ? "match" : shot.Transition;

    // Recompute only facts visible now. A local change therefore follows a returning object,
    // survives intervening cutaways and stops at the next recorded change of that property.
    internal static IEnumerable<string> Carry(SongClipScoreContext context, SongClipReference[] pictures, int[] visible)
    {
        var action = string.Join(" ", context.Phases.Select(p => $"{p.Action} {p.Result}"));
        foreach (var fact in context.State)
        {
            string subject = fact.Entity.Trim();
            if (subject.StartsWith("ref", StringComparison.OrdinalIgnoreCase) && int.TryParse(subject.AsSpan(3), out int id))
            {
                if (id < 1 || id > pictures.Length) continue;
                var identity = pictures[id - 1].Direction?.EntityId;
                int image = visible.FirstOrDefault(n => n == id || identity is { Length: > 0 }
                    && pictures[n - 1].Direction?.EntityId == identity);
                if (image == 0) continue;
                subject = Subject(image);
            }
            else if (!MentionsEntity(action, subject)) continue;
            yield return $"Opening state of {subject} ({fact.Property.Replace('_', ' ')}) — {fact.Value}";
        }
    }

    // An unnumbered object can also be the material of another subject. Carry its
    // facts only where the phrase is used independently, not as a noun modifier.
    internal static bool MentionsEntity(string action, string subject) =>
        subject.Length > 0 && Regex.IsMatch(action, @"(?<![\p{L}\d])" + Regex.Escape(subject) +
            @"(?=$|[.,!?:'’)]|\s+(?:and|or|but|as|while|is|are|has|have|was|were|remains?|stays?|stands?|lies?|rests?|sits?|moves?|falls?|rises?|turns?|rolls?|glows?|on|in|by|from|into|through|at|with|without|to|of|under|above|behind|beside|towards?|near|inside|outside|against|between|across|over|before|after)\b)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private string Compose(Frame frame, LightCamera camera, CastMember[] cast, Requirement[] required)
    {
        var text = new StringBuilder();
        void Add(string sentence) => text.Append(sentence.Trim().TrimEnd('.')).Append(". ");
        if (frame.Actors.Length != 0)
            Add(DescribedCast + string.Join(" and ", frame.Actors.Select(a => a.Description.TrimEnd('.', ' '))));
        var pictured = frame.Photos.Where(i => Pictures[i - 1].Direction?.Category is not ("appearance" or "style" or "staging"))
            .DistinctBy(i => Pictures[i - 1].Direction?.EntityId ?? Pictures[i - 1].File).ToArray();
        foreach (var number in pictured) Add(Identity(number, cast));
        foreach (var garment in frame.Clothing) Add(garment);
        foreach (var fact in Carry(frame.Context, Pictures, frame.Photos)) Add(fact);
        foreach (var (phase, i) in frame.Context.Phases.Select((p, i) => (p, i)))
        {
            var windows = required.Where(e => frame.Beats[i].EventIds.Contains(e.Id)
                    && e.Start.HasValue && e.End.HasValue && Fits(e.Start, e.End, frame.Slot.StartSeconds, frame.Slot.EndSeconds))
                .Select(e => (From: Math.Max(0, e.Start!.Value - frame.Slot.StartSeconds),
                    To: Math.Min(frame.Slot.EndSeconds, e.End!.Value) - frame.Slot.StartSeconds)).ToArray();
            if (windows.Length > 0 && (windows.Length > 1 || windows[0].From > 1d / 24
                || windows[0].To < frame.Slot.DurationSeconds - 1d / 24))
                Add("Perform the required actions in order within these local time windows — " +
                    string.Join(", ", windows.Select(w => FormattableString.Invariant($"{w.From:0.###} to {w.To:0.###} seconds"))));
            if (phase.Frame > 0) text.Append(FormattableString.Invariant($"At {phase.Frame / 24d:0.###} seconds, "));
            if (phase.Continuation) Add("the action is already underway");
            Add(phase.Action);
            if (phase.Completes) Add(phase.Result);
        }
        Add(camera.Motion);
        Add(camera.Focus);
        if (!SongClipScoreRender.HidesMouth(text.ToString()))
        {
            var vocal = VoiceText(Materials, Pictures, frame.Photos, Vocals(frame.Slot.StartSeconds, frame.Slot.EndSeconds), frame.Actors);
            if (camera.VocalFace != false || VoiceMode(vocal) != "directed") text.Append(vocal);
        }
        return text.ToString().Trim();
    }

    internal SongClipMontagePlan Plan(LightProduction state, SongClipLyricSource song)
    {
        var board = state.Board!;
        if (draft.VocalPolicy?.Closer == true) _refrains = LightVocalPolicy.Refrains(song);
        var shots = new List<SongClipMontageShot>();
        var cast = Members(state);
        var requirements = Scheduled(state);
        LightActor[] priorActors = [];
        foreach (var slot in board.Analysis.Slots)
        {
            var frame = FrameAt(state, slot);
            var camera = VocalCamera(frame, state.Cameras[slot.Index - 1]);
            var row = new SongClipMontageShot(slot.Index, slot.StartSeconds, slot.DurationSeconds,
                Compose(frame, camera, cast, requirements), Protocol.Anchors(song, slot), camera.Transition, Performer(frame.Photos) || frame.Actors.Length > 0,
                frame.Photos, camera.ShotSize, camera.CameraAngle);
            CheckVocalCommand(frame, row.Prompt);
            shots.Add(row with { Transition = frame.Photos.Length < SongClipReferences.MaximumCount && priorActors.Select(a => a.Card).SequenceEqual(frame.Actors.Select(a => a.Card))
                ? Transition(shots.LastOrDefault(), row) : "fresh" });
            priorActors = frame.Actors;
        }
        var plan = Protocol.Parse(Encode(new { globalStyle = state.Style, shots }), attempt, board.Analysis,
            board.Analysis.Slots, board.Model, state.Roles.Length == 0 ? null : state.Roles,
            committedStyle: true, supplyTimedAnchors: true, englishPrompts: true, scoreReview: true);
        if (shots.Where((shot, i) => Encode(shot) != Encode(plan.Shots[i])).Any()) throw Mismatch();
        return plan;
    }

    // Outcomes of earlier phases precede the next action. Presenting all of them at the end
    // can make an already finished pose look like the result of a later, incomplete movement.
    internal static (string Action, string Result) DescribeActions(LightBeat[] beats, SongClipScorePhase[] phases,
        string continuing, bool legacy)
    {
        var actions = beats.Select((b, i) => (phases[i].Continuation ? "… " : "") + b.Action).ToArray();
        if (legacy)
        {
            var results = beats.Where((_, i) => phases[i].Completes).Select(b => b.Result).ToArray();
            return (string.Join(" ", actions), results.Length == 0 ? continuing : string.Join(" ", results));
        }
        for (int i = 0; i + 1 < actions.Length; i++)
            if (phases[i].Completes) actions[i] += " → " + beats[i].Result;
        return (string.Join("\n", actions), phases[^1].Completes ? beats[^1].Result : continuing);
    }

    internal LightScene[] Describe(LightProduction state, SongClipMontagePlan plan, string[] commands)
    {
        var rows = new List<LightScene>();
        var song = SongClipVisualProtocol.Source(attempt);
        foreach (var shot in plan.Shots)
        {
            var slot = state.Board!.Analysis.Slots[shot.Index - 1];
            var frame = FrameAt(state, slot);
            var cast = frame.Photos.Select(number =>
            {
                var file = Pictures[number - 1].File;
                var card = Materials.Cards.FirstOrDefault(c => c.Files.Contains(file));
                return $"№{number} · {(string.IsNullOrWhiteSpace(card?.Name) ? Pictures[number - 1].Description : card.Name)}";
            }).Concat(frame.Actors.Select(a => Materials.Cards[a.Card - 1].Name is { Length: > 0 } name ? name : a.Description));
            CheckVocalCommand(frame, commands[shot.Index - 1]);
            var vocals = LightVocalDisplay.Describe(Materials, song, slot.StartSeconds, slot.EndSeconds, l);
            var (action, result) = DescribeActions(frame.Beats, frame.Context.Phases,
                l("LightPro.Director.Continues"), state.Wardrobe == null);
            rows.Add(new(slot.Index, slot.StartSeconds, slot.EndSeconds, string.Join("\n", SongClipSceneTiming.Lines(song, slot)),
                vocals, string.Join(", ", cast), action, result,
                VocalCamera(frame, state.Cameras[shot.Index - 1]).Summary, commands[shot.Index - 1], frame.Events));
        }
        if (!Scheduled(state).All(e => rows.Any(r => r.EventIds.Contains(e.Id) && Fits(e.Start, e.End, r.Start, r.End))))
            throw new InvalidDataException("LightPro.Director.LostEvent");
        return rows.ToArray();
    }
}
