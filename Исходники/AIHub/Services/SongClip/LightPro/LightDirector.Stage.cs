using System.IO;
using System.Text.RegularExpressions;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;
using Protocol = AIHub.Services.SongClip.SongClipMontageProtocol;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    private sealed record Requirement(string Id, string Card, string Action, string Result, double? Start, double? End);
    private Requirement[] Required => Materials.OrderedEvents().Select(e =>
        new Requirement(e.Id, Materials.Cards.First(c => c.Events.Contains(e)).Name,
            e.Action, e.Result, e.Start, e.End)).ToArray();

    private object[] Cast() => Materials.Cards.Where(c => !c.Empty).Select(c => (object)new
    {
        card = Materials.Cards.IndexOf(c) + 1,
        c.Name, c.Category, c.Role, c.Parts, c.Target, c.Keep, c.Description,
        pictures = Pictures.Select((p, i) => (p.File, number: i + 1)).Where(p => c.Files.Contains(p.File)).Select(p => p.number)
    }).ToArray();

    internal static bool Fits(double? start, double? end, double from, double to) =>
        (start is null || start < to) && (end is null || end > from);

    // Reserve room for later fixed events before asking Gemma to place free ones.
    // The overlap relation uses half-open intervals, just like lyric scheduling.
    internal static int[][] Windows(LightProMaterials materials, Board.Cell[] cells)
    {
        var events = materials.OrderedEvents();
        int limit = cells.Length;
        var windows = new int[events.Count][];
        for (int i = events.Count - 1; i >= 0; i--)
        {
            var e = events[i];
            var available = Enumerable.Range(1, limit)
                .Where(j => Fits(e.Start, e.End, cells[j - 1].Start, cells[j - 1].End)).ToArray();
            // A rounded boundary can overlap a neighbour by less than a frame. Prefer
            // intervals containing actual frames, while keeping genuinely short cues.
            if (e.Start is double a && e.End is double b)
            {
                var interior = available.Where(j =>
                    Math.Min(b, cells[j - 1].End) - Math.Max(a, cells[j - 1].Start) >= 1d / 24).ToArray();
                if (interior.Length > 0) available = interior;
            }
            if (available.Length == 0) throw new InvalidDataException("LightPro.Director.OutOfRange");
            windows[i] = available;
            limit = available[^1];
        }
        return windows;
    }

    private async Task PlaceAsync(LightProduction state, Board.Cell[] cells, CancellationToken token)
    {
        var events = Required;
        var windows = Windows(Materials, cells);
        if (events.Any(e => string.IsNullOrWhiteSpace(e.Id)) || events.Select(e => e.Id).Distinct().Count() != events.Length)
            throw Mismatch();
        if (state.Style.Length == 0)
        {
            report(.06, l("LightPro.Director.Events"));
            var (style, model) = await Ask("""
                Choose ONE photographic treatment for every single frame. Write one short English sentence.
                Use only medium, palette, contrast, light quality and grain. Keep the requested art style.
                Do not describe what is filmed. Omit objects, characters, places, wardrobe, materials,
                actions, motion and effects even when important in the story. These belong only to local shots.
                """, Encode(new { draft.Intent, styleReferences = Materials.Cards.Where(c =>
                    c.Category is "style" or "palette" or "light" or "mood").Select(c => new { c.Role, c.Keep, c.Description }) }),
                Obj(("style", Text(24, 160))), 160, false, raw =>
                {
                    var value = Read<Dictionary<string, string>>(raw).GetValueOrDefault("style");
                    if (value is not { Length: >= 24 and <= 160 } || !EnglishText(value))
                        throw Invalid();
                    SongClipVisualProtocol.ValidatePromptText(value, 160);
                    return "Use the following visual style. " + value;
                }, token);
            state.Style = style;
            state.Model = model;
            save();
        }
        while (state.Placements.Length < events.Length)
        {
            int from = state.Placements.Length;
            var (placements, _) = await Page(Math.Min(12, events.Length - from), size =>
            {
                var page = events.Skip(from).Take(size).Select((e, i) => new
                {
                    key = "e" + (from + i + 1), e.Id, e.Card, e.Action, e.Result, e.Start, e.End,
                    available = windows[from + i].Where(x => x >= (state.Placements.LastOrDefault()?.Cell ?? 1)).ToArray()
                }).ToArray();
                if (page.Any(x => x.available.Length == 0)) throw new InvalidDataException("LightPro.Director.OutOfRange");
                var schema = Obj(page.Select(x => (x.key, (object)new { type = "integer", @enum = x.available })).ToArray());
                return Ask("""
                    Assign each required event to ONE eligible music cell. Keep ascending event order, even when
                    two subsequent events must share one cell. Preserve the causal dependencies
                    in the approved story. Respect time windows, lyrics, participants and already placed events.
                    Spread distinct actions over time. Do not assign a second first occurrence.
                    """, Encode(new { draft.Intent, draft.Story, page, assigned = state.Placements,
                        timeline = cells.Select((c, i) => new { cell = i + 1, start = Math.Round(c.Start, 3), c.Lyrics }) }),
                    schema, 540 + size * 42, LightRules.Staging, raw =>
                    {
                        var answer = Read<Dictionary<string, int>>(raw);
                        var placements = page.Select(x => answer.TryGetValue(x.key, out var slot) && x.available.Contains(slot)
                            ? new LightPlacement(x.Id, slot) : throw Invalid()).ToArray();
                        if (!placements.SequenceEqual(placements.OrderBy(x => x.Cell))) throw Invalid();
                        return placements;
                    }, token);
            });
            state.Placements = [.. state.Placements, .. placements];
            save();
        }
    }

    private const string Stage = """
        Stage the approved music video as a continuity director. Produce ONE concrete, visible development for
        each requested key in order. Preserve the approved story, the actual lyrics, casting and ALL required
        actions with their results in their assigned cells. Respect accepted story exceptions and the author's
        latest explicit corrections over earlier suggestions. Treat the current physical state as authoritative.
        Continue prior actions without replaying them. A repeated chorus does not reverse time. Keep the ending
        for the final cells only. Use one world per cell. Link carry continues an action and turn begins a beat.
        Plane present is physical reality, portrayed a memory or imagined world, detail an insert, together a
        deliberate blend. Give the visual medium, not shot size, in medium. Keep it stable across the song.
        Distinguish objects under construction from completed and animated characters. Show only the parts
        already made, with no autonomous movement until the intended reveal. Match each card's materials,
        garment pieces, exposed areas and relative size. Never borrow another character's costume or materials.
        Keep requested observers visible at their stated scale in the background where framing allows.
        Store changes only for lasting physical facts. Put gestures, looks and expressions in the action alone.
        Pace is the intended shot length in whole seconds. In English, describe the physical action in moment,
        its visible consequence in result, and only durable NEW facts in changes (or []). Reuse stable entity
        keys only in changes.entity. Use ref followed by the FIRST PHOTO NUMBER for a pictured entity.
        Use English nouns such as woman, man and brass key for unpictured subjects.
        In moment and result always name people and objects in plain English, with consistent appearance, material
        and colour. Never write IDs, indices or placeholders in descriptions, even if a character is pictured.
        Write a brief, faithful translation for the author in actionSummary and resultSummary in authorLanguage.
        In visibleCards list each visible CARD number with the exact English noun phrase copied from this
        cell's moment or result that shows it. Include observers, visible parts and both members of a pair.
        Always use the exact English name from the card in moment or result, even for an observer, a
        continuation or a visible body part. Never use scenery as proof of a person. Omit a finished character's picture when
        only loose materials for making it are present. Use hiddenCards only for named but absent
        subjects (e.g. someone being remembered). Then select corresponding PHOTO numbers in photos, plus
        any applicable style or setting references. Never select an absent character. Respect scope and time.
        Multiple views of one identity never imply multiple people. Distinguish each person's role in the action.
        For an on-screen singer from a card with voices but WITHOUT pictures, give the card number and a short,
        consistent English physical description in actors. Use [] otherwise. Do not select another singer's photo.
        Where requiredVocalCards is nonempty, show EACH listed card in the same frame throughout the action,
        including close details. Keep their faces unobstructed. Respect standingVocalFraming even if the story omits it.
        In a closer vocalView use the same physical position. The lens brings the singer into close view.
        Give only physical actions and positions. Avoid any off-screen, rear view or cutaway description in these cells.
        Otherwise a voice alone does not put anyone on screen. Actors may react, listen or be absent. Do not describe
        singing, speech, lips, optics, camera cuts, titles or lyrics. These are directed separately. No commands,
        internal codes, reference tags or subtitles in the prose. Keep each action under 35 words.
        """;
    private sealed record StageAnswer(string Link, string Plane, string Medium, int Pace, string Moment, string Result,
        SongClipScoreDelta[] Changes, int[] Photos, string ActionSummary, string ResultSummary, LightActor[] Actors)
    {
        public Appearance[] VisibleCards { get; init; } = [];
        public int[] HiddenCards { get; init; } = [];
    }
    private sealed record Cue(string Key, double Start, double End, string[] Lyrics, string[] EventIds);

    private object StageSchema()
    {
        var change = Obj(("entity", Text(1, 48)), ("property", Text(1, 48)), ("value", Text(1, 96)));
        var cards = new { type = "array", maxItems = Materials.Cards.Count, items = Number(1, Math.Max(1, Materials.Cards.Count)) };
        return Obj(("link", Choice("carry", "turn")), ("plane", Choice("present", "portrayed", "together", "detail")),
            ("medium", Text(2, 96)), ("pace", Number(2, 15)), ("moment", Text(4, 420)), ("result", Text(4, 180)),
            ("changes", new { type = "array", maxItems = 3, items = change }),
            ("visibleCards", new { type = "array", maxItems = Materials.Cards.Count,
                items = Obj(("card", cards.items), ("phrase", Text(1, 96))) }), ("hiddenCards", cards),
            ("photos", new { type = "array", maxItems = Math.Min(Pictures.Length, SongClipReferences.MaximumCount),
                items = Number(1, Math.Max(1, Pictures.Length)) }),
            ("actionSummary", Text(4, 380)), ("resultSummary", Text(2, 210)),
            ("actors", new { type = "array", maxItems = Materials.Cards.Count(c => c.Files.Length == 0 && c.Parts.Length > 0),
                items = Obj(("card", Number(1, Math.Max(1, Materials.Cards.Count))), ("description", Text(4, 145))) }));
    }

    private async Task<LightBeat[]> DirectAsync(LightProduction state, Cue[] page, Board.Note[] previous, object? revision,
        bool requirePerformer, CancellationToken token)
    {
        var required = Required;
        var members = Members(state);
        var payload = new
        {
            draft.Intent, draft.Story, state.Style, draft.Vertical, totalSeconds = analysis.DurationSeconds, authorLanguage = Language,
            acceptedStoryExceptions = draft.Warnings.Where(w => w.Accepted).Select(w => new { w.Fragment, w.Reason }),
            standingVocalFraming = draft.VocalPolicy?.Instruction,
            cast = Cast(), references = state.Roles, priorState = SongClipScoreMemory.Current(previous)
                .Where(c => !Transient(c.Property)),
            lastEvents = previous.TakeLast(2).Select(n => new { n.Moment, n.Result }),
            turns = previous.Where(n => n.Link == "turn").TakeLast(6).Select(n => n.Result),
            requested = page.Select(c => new
            {
                c.Key, c.Start, c.End, c.Lyrics, voices = Vocals(c.Start, c.End),
                requiredVocalCards = RequiredVocalCards(c.Start, c.End),
                vocalView = RequiredVocalCards(c.Start, c.End).Length > 0 ? VocalView(c.Start, c.End) : "",
                required = required.Where(e => c.EventIds.Contains(e.Id))
            }),
            revision
        };
        var (beats, _) = await Ask(Stage + "\n" + LightRules.H3 + (Pictures.Length > 0
                ? "\nOnly changes.entity may use ref1 etc for a pictured subject, using the first photo number of that identity."
                : "") + (requirePerformer
                ? "\nAt least one cell here must show a performer from the supplied performer photos." : ""),
            Encode(payload), Obj(page.Select(x => (x.Key, StageSchema())).ToArray()),
            620 + 420 * page.Length, LightRules.Staging, raw =>
            {
                var rows = Read<Dictionary<string, StageAnswer>>(raw);
                LightBeat? last = revision is null ? state.Beats.LastOrDefault() : null;
                var result = page.Select(c =>
                {
                    if (!rows.TryGetValue(c.Key, out var row) || row is null) throw Invalid();
                    var vocalCards = RequiredVocalCards(c.Start, c.End);
                    if (vocalCards.Length > 0)
                    {
                        row = row with { Moment = UntimedAction(row.Moment), Result = UntimedAction(row.Result) };
                        if (SongClipScoreRender.HidesMouth(row.Moment + " " + row.Result)) throw Invalid();
                    }
                    var changes = row.Changes.Select(d => d with
                        { Entity = StateKey(d.Entity, members) }).ToArray();
                    var note = new Board.Note(row.Link, row.Plane, row.Medium, row.Pace, row.Moment)
                        { Result = row.Result, Changes = changes, Then = [] };
                    if (!Board.Valid(note) || row.Photos.Length > SongClipReferences.MaximumCount
                        || row.Photos.Any(id => id <= 0 || id > Pictures.Length)
                        || !EnglishText(row.Moment + " " + row.Result)
                        || changes.Any(d => !EnglishText($"{d.Property} {d.Value}") ||
                            !ValidEntity(d.Entity, Pictures.Length))
                        || row.Actors.Any(a => a == null || a.Card < 1 || a.Card > Materials.Cards.Count
                            || Materials.Cards[a.Card - 1] is not { Files.Length: 0, Parts.Length: > 0 }
                            || !EnglishText(a.Description))
                        || row.Actors.Select(a => a.Card).Distinct().Count() != row.Actors.Length
                        || string.IsNullOrWhiteSpace(row.ActionSummary) || string.IsNullOrWhiteSpace(row.ResultSummary))
                        throw Invalid();
                    if (row.VisibleCards.Any(v => v == null || string.IsNullOrWhiteSpace(v.Phrase))
                        || row.VisibleCards.Select(v => v.Card).Concat(row.HiddenCards).Any(id => id <= 0 || id > Materials.Cards.Count)
                        || row.VisibleCards.Any(v => row.HiddenCards.Contains(v.Card)))
                        throw Invalid();
                    var beat = new LightBeat(c.Key, note, row.Photos.Distinct().Order().ToArray(),
                        row.ActionSummary, row.ResultSummary, c.EventIds) { Actors = row.Actors.OrderBy(a => a.Card).ToArray() };
                    if (vocalCards.Any(card => Materials.Cards[card - 1].Files.Length == 0
                        && !beat.Actors.Any(a => a.Card == card))) throw Invalid();
                    last = beat with { Photos = ResolvePictures(members, beat, row.VisibleCards, row.HiddenCards, last) };
                    return last;
                }).ToArray();
                if (requirePerformer && !result.Any(b => Performer(b.Photos))) throw Invalid();
                return result;
            }, token);
        var summaries = await ExplainAsync(beats.SelectMany(b => new[] { b.Action, b.Result }).ToArray(), token);
        return beats.Select((b, i) => b with { Action = summaries[2 * i], Result = summaries[2 * i + 1] }).ToArray();
    }

    internal static string StateKey(string entity, CastMember[] members)
    {
        var key = entity.Trim();
        var id = Regex.Match(key, @"^(card|ref|picture)[\s#_-]*(\d+)$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (id.Success)
        {
            if (!int.TryParse(id.Groups[2].Value, out var number)) throw Invalid();
            if (id.Groups[1].Value.Equals("card", StringComparison.OrdinalIgnoreCase))
                return "ref" + (members.FirstOrDefault(c => c.Card == number)?.Images[0] ?? throw Invalid());
            return "ref" + (members.FirstOrDefault(c => c.Images.Contains(number))?.Images[0] ?? number);
        }
        var named = members.Where(c => key.Length > 0 && (c.Name.Equals(key, StringComparison.OrdinalIgnoreCase)
            || c.Alias.Equals(key, StringComparison.OrdinalIgnoreCase))).ToArray();
        return named.Length == 1 ? "ref" + named[0].Images[0] : key;
    }

    private static bool ValidEntity(string entity, int pictures)
    {
        var key = Regex.Match(entity, @"^ref(\d+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return key.Success ? int.TryParse(key.Groups[1].Value, out var index) && index >= 1 && index <= pictures
            : EnglishText(entity);
    }

    private static bool Transient(string property) => Regex.IsMatch(property.Trim().Replace('_', ' '),
        @"^(?:(?:facial |face )?expression|emotion|mood|reaction|gaze|(?:hand|eye|arm|head) position|gesture|pose)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool EnglishText(string text) => SongClipScreenwriterTranslation.IsEnglish(text)
        && !Regex.IsMatch(text, @"[-–—,;:]\s*[.!?](?:\s|$)|(?:[-–—,;:]|\b(?:and|of|the|with|from|into|through|toward))\s*[.!?]?\s*$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)
        && !Regex.IsMatch(text, @"[<>]|\b(?:ref(?:erence)?[ #_-]*\d+|sings?|singing|lip[- ]?sync|subtitles?|cut to)\b",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private bool Performer(int[] pictures) => pictures.Any(i => Pictures[i - 1].Kind == "performer");

    private async Task StageAsync(LightProduction state, SongClipLyricSource song, Board.Cell[] cells, CancellationToken token)
    {
        if (state.Board is not null) return;
        var cues = cells.Select((c, i) => new Cue(c.Id, c.Start, c.End, c.Lyrics,
            state.Placements.Where(p => p.Cell == i + 1).Select(p => p.EventId).ToArray())).ToArray();
        while (state.Beats.Length < cells.Length)
        {
            int from = state.Beats.Length;
            report(.12 + .35 * from / cells.Length, $"{l("LightPro.Director.Stage")} · {from + 1}/{cells.Length}");
            var beats = await Page(Math.Min(5, cells.Length - from), size => DirectAsync(state, cues[from..(from + size)],
                state.Beats.Select(b => b.Note).ToArray(), null,
                from + size == cells.Length && draft.VocalPolicy == null && Pictures.Any(p => p.Kind == "performer")
                    && !state.Beats.Any(b => Performer(b.Photos)), token));
            state.Beats = [.. state.Beats, .. beats];
            save();
        }
        var fixedCuts = state.Beats.Select((b, i) => i > 0 &&
            (!b.Photos.SequenceEqual(state.Beats[i - 1].Photos)
                || !b.Actors.Select(x => x.Card).SequenceEqual(state.Beats[i - 1].Actors.Select(x => x.Card))
                || b.EventIds.Length != 0 || state.Beats[i - 1].EventIds.Length != 0))
            .ToArray();
        var board = Board.ScheduleClock(attempt, analysis, song, cells, state.Beats.Select(b => b.Note).ToArray(),
            state.Model ?? throw Mismatch(), token, fixedCuts);
        board.Validate(analysis);
        state.Board = board;
        save();
    }
}
