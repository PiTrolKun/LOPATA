using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    private sealed record ChangeSource(string Text, string Origin, int Cell = 0, double? Start = null);
    private sealed record WardrobeTiming(string Item, int Source, int Cell, string Kind, string Part, string Motion,
        string After, bool Visible, string NewLook, string Quote);
    private sealed record ChangesReply(WardrobeTiming[] Changes);

    // Only a settled fit is carried across cuts. An answer can mix a lasting condition and
    // "is sliding..." in separate clauses even when it supplies the movement field correctly.
    internal static string SettledFit(string text)
    {
        const string ongoing = @"\b(?:(?:is|are|keeps?|continues?)\s+(?:slowly\s+)?(?:slipping|sliding|falling|moving|dropping|shifting|tearing|breaking|loosening|rising|sagging|descending|coming\s+loose)|(?:slips?|slides?|moves?|shifts?|drops?|falls?|rises?)\s+(?:further|again|down|up|off|lower|higher)|(?:starts?|begins?|continues?)\s+to\s+(?:slip|slide|fall|drop|move|loosen|shift|tear|break))\b";
        static bool Active(string value) => System.Text.RegularExpressions.Regex.IsMatch(value, ongoing,
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        if (!Active(text)) return text.Trim();
        var facts = System.Text.RegularExpressions.Regex.Split(text, @"(?i:\s+(?:and|while|but)\s+|[.;,]\s+)");
        return string.Join(". ", facts.Where(c => !Active(c)).Select(c => c.Trim().TrimEnd('.'))
            .Where(c => c.Length > 2));
    }

    private const string ChangeInstructions = """
        Read the numbered sources of clothing changes for this one character. Return only changes explicitly
        requested for that character. All descriptions must be in ENGLISH. Only quote stays in the source language.
        An approved answer supersedes earlier ideas AND generated story details. Cover every distinct action
        in approved answers and every required event. A casual description of what someone wears is not an action.
        Track the actual garment that moves. When a fastener or strap changes, choose its garment, never clothing
        underneath it. An answer about a layer may describe a change to an entirely DIFFERENT item.
        State each action ONCE where it happens. Never spread a slight movement across many cells. Do not copy
        the same action from multiple sources. Do not invent further actions. Return [] if there is no change.
        For quote copy EXACTLY the continuous phrase that requests the change from the original source.
        Include the PLACE even if it is the first word of the sentence, verb, part, amount and trigger.
        No translation or paraphrase in quote.
        Source points to the number that DIRECTLY gives that quote. Cell is the matching music interval.
        Respect any fixed cell. If no timeline, estimate the cell from the narrative and totalCells.
        A newer approved answer limits all earlier descriptions including the idea. It is the only permission
        for changes to the items it specifies, alongside separate required events. A camera movement is never
        permission to change an item. A failed attempt to adjust clothing does not change it.
        Follow the latest approved answers even when an older event also describes what happened underneath.
        No exposure, displacement or removal of any other layer without an explicit action to that layer.
        A person touching, holding or looking at a garment is not a second fit change. Describe only fabric
        and fastenings in motion, after and newLook. No anatomy or actor reaction. If no time, choose the moment
        for this action in the song. Use the specified amount exactly. Keep it bounded. If the character fixes
        or replaces something later, record that as a separate change. Use the actual garment name for item.
        Part is the exact moving piece in English, INCLUDING its side, color or fastener if specified.
        Use an independent noun phrase. If just the cuff moves give "left cuff", never the whole shirt.
        Use the garment itself only if the entire garment moves. Must identify the part for damage too.
        Motion MUST say what happens to the part, including the distance where given. A trigger by itself
        is not a clothing motion. Include a brief physical trigger only after describing the change.
        Leave body movement, storyline and other outcomes to the staging pass. Do not copy the full event.
        After = static position of that piece only, NOT another action. State the new offset and side
        explicitly. For a known distance, preserve the number and unit in the resulting position as well.
        Do not include movement, progress or 'further' in after. Write "fastened one cm lower", not "is sliding".
        A slight shift, fixing a strap or straightening out the same garment is adjust. A torn or broken
        fastener on the same item is damage. Replace means a completely different garment with its own newLook.
        The position holds from then on. Visible = whether this item
        is visible AFTER the action. Record any newly seen or hidden layer at the SAME cell as the corresponding
        removal or cover. Keep newLook EMPTY for changes of position, readjustment, concealing or revealing a layer.
        Only for explicit damage or replacement, give a new full fixed appearance including unchanged features.
        Do not substitute damage for a slight shift. Do not anticipate a later change.
        """;

    private async Task<LightWardrobe[]> ScheduleWardrobeAsync(LightProduction state, Board.Cell[] cells,
        LightCard card, LightWardrobe[] items, CancellationToken token)
    {
        if (cells.Length == 0) return items;
        var sources = new List<ChangeSource>();
        foreach (var e in card.Events)
        {
            var pin = state.Placements.FirstOrDefault(p => p.EventId == e.Id);
            sources.Add(new($"{e.Action} {e.Result}".Trim(), "required event", pin?.Cell ?? 0, e.Start ?? pin?.Window?.Start));
        }
        void Add(string origin, IEnumerable<string> texts)
        {
            foreach (var text in texts)
                if (!string.IsNullOrWhiteSpace(text) && !sources.Any(s => s.Text == text.Trim()))
                    sources.Add(new(text.Trim(), origin));
        }
        Add("approved", draft.Resolutions.Where(d => d.CardId == card.Id).Select(x => x.Answer));
        Add("approved", card.Wardrobe.Select(x => x.Allowed));
        Add("correction", [draft.Correction, Materials.Correction]);
        Add("role", [card.Target]);
        Add("author", draft.Decisions.Select(x => x.Answer));
        Add("idea", [draft.Idea]);
        // A tentative story cannot grant permission to move clothes again when the wearer has
        // a specific agreement with the author. Resolve the time separately, AFTER the list is fixed.
        if (!sources.Any(s => s.Origin == "approved"))
            Add("story", [draft.Story]);
        if (sources.Count == 0) return items;
        var passages = state.StoryClock?.Passages ?? [];
        var change = Obj(("source", Number(1, sources.Count)), ("quote", Text(2, 220)),
            ("item", new { type = "string", @enum = items.Select(p => p.Item).ToArray() }),
            ("cell", Number(1, cells.Length)),
            ("kind", new { type = "string", @enum = new[] { "adjust", "reveal", "conceal", "damage", "replace" } }),
            ("part", Text(2, 70)), ("motion", Text(3, 165)), ("after", Text(2, 145)), ("visible", new { type = "boolean" }),
            ("newLook", Text(0, 225)));
        var schema = Obj(("changes", new { type = "array", items = change, maxItems = 12 + card.Events.Count }));
        var (instructions, _) = await Ask(ChangeInstructions, Encode(new
        {
            card.Name, garments = items.Select(t => new { t.Item, t.Identity, t.Fit, t.Visible }),
            timeline = passages.Length > 0 ? null : cells.Select((c, n) => new { cell = n + 1, seconds = Math.Round(c.Start, 2), c.Lyrics }),
            totalCells = cells.Length,
            sources = sources.Select((s, n) => new { source = n + 1, s.Origin, fixedCell = s.Cell, s.Text })
        }), schema, 2900 + 225 * card.Events.Count, LightRules.Staging, raw =>
        {
            var changes = Read<ChangesReply>(raw).Changes;
            foreach (var m in changes)
            {
                if (m.Cell < 1 || m.Cell > cells.Length || m.Source < 1 || m.Source > sources.Count ||
                    !items.Any(i => i.Item == m.Item) ||
                    string.IsNullOrWhiteSpace(m.Part) || !EnglishText(m.Part + " " + m.Motion + " " + m.After + " " + m.NewLook)
                    || SettledFit(m.After).Length < 2 || m.Kind == "replace" && SettledFit(m.NewLook).Length < 2)
                    throw Invalid();
            }
            return changes.Select(m => BindInstruction(m, sources)).OfType<WardrobeTiming>()
                .OrderBy(m => m.Source).DistinctBy(m => (m.Item, m.Kind, LightCue.Normal(m.Part), LightCue.Normal(m.Quote))).ToArray();
        }, token);
        var placed = await DateChangesAsync(card.Id, instructions, sources, cells, passages, token);
        var rows = items.ToDictionary(i => i.Item, _ => new List<LightWearMove>());
        foreach (var m in placed.OrderBy(m => m.Cell))
        {
            var source = sources[m.Source - 1];
            var moves = rows[m.Item];
            var at = FirstChangeFrame(cells[m.Cell - 1], source.Start);
            var permanent = m.Kind is "damage" or "replace";
            // The model often abbreviates the position or motion ("one inch lower").
            // Retain which part changed through subsequent shots and after reopening.
            var part = m.Part.Trim().TrimEnd('.');
            string Named(string value) => LightCue.Contains(value, part) ? value : part + " — " + value;
            var fit = Named(SettledFit(m.After));
            if (m.Kind == "adjust") fit = RetainOffset(fit, m.Motion);
            var motion = Named(m.Motion);
            if (moves.Any(x => x.At == at && (x.Evidence != source.Text || x.Motion == motion))) continue;
            // Damage changes a detail of the same item. The static result may already
            // describe the damage in full, with no second description of the entire garment.
            // Keep its identity through subsequent readjustments, even in this same cell.
            var look = permanent ? SettledFit(m.NewLook) : "";
            if (m.Kind == "replace" && look.Length < 2) throw Invalid();
            if (m.Kind == "damage")
            {
                var prior = moves.Where(x => x.At <= at && x.NewLook.Length > 0).OrderBy(x => x.At).LastOrDefault();
                var identity = prior?.NewLook ?? items.Single(i => i.Item == m.Item).Identity;
                // Preserve details the abbreviated damage description may omit.
                var difference = look.Length == 0 ? fit : Named(look);
                look = identity.TrimEnd(' ', '.') + ". Same item, except for this change — " + difference;
            }
            moves.Add(new(at, motion, fit, m.Visible, look, source.Text));
        }
        return items.Select(i => i with { Changes = rows[i.Item].OrderBy(m => m.At).ToArray() }).ToArray();
    }

    internal static string RetainOffset(string fit, string motion)
    {
        const string length = @"\b(?:\d+(?:[.,]\d+)?|one|two|three|four|five|half an?|an?)[ -]?(?:mm|cm|inches|inch|centimet(?:er|re)s?|millimet(?:er|re)s?)\b";
        const System.Text.RegularExpressions.RegexOptions options =
            System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant;
        if (System.Text.RegularExpressions.Regex.IsMatch(fit, length, options)) return fit;
        var distance = System.Text.RegularExpressions.Regex.Match(motion, length, options);
        // Keep the distance as a static state. Do not copy the motion verb or an
        // unrelated dimension (e.g. the height of a jump) into subsequent shots.
        if (!distance.Success || !System.Text.RegularExpressions.Regex.IsMatch(motion,
                @"\b(?:shift|slip|slid|lower|rais|lift|adjust|shorten|lengthen|tighten|loosen|tug|pull|drop|sag)\w*\b",
                options) || System.Text.RegularExpressions.Regex.IsMatch(motion, @"\b(?:jump|leap|step|arm|hand|foot)\w*\b.{0,18}" + length, options))
            return fit;
        return fit.TrimEnd('.', ' ') + ", offset by " + distance.Value;
    }

    internal static int FirstChangeFrame(Board.Cell cell, double? start)
    {
        int first = Board.Snap(cell.Start);
        if (start is not { } cue || cue <= cell.Start || cue >= cell.End) return first;
        return Math.Clamp((int)Math.Ceiling(cue * 24 - 1e-7), first, Math.Max(first, Board.Snap(cell.End) - 1));
    }

    private static WardrobeTiming? BindInstruction(WardrobeTiming proposal, List<ChangeSource> sources)
    {
        if (string.IsNullOrWhiteSpace(proposal.Quote)) return null;
        // Match a literal author passage, never accept a generated paraphrase as permission.
        var text = LightCue.Normal(proposal.Quote);
        if (text.Length < 2) return null;
        bool Match(ChangeSource source) => LightCue.Contains(source.Text, text);
        if (Match(sources[proposal.Source - 1])) return proposal;
        int index = sources.FindIndex(Match);
        return index >= 0 && !sources.Skip(index + 1).Any(Match) ? proposal with { Source = index + 1 } : null;
    }

    private async Task<WardrobeTiming[]> DateChangesAsync(string cardId, WardrobeTiming[] actions, List<ChangeSource> sources,
        Board.Cell[] cells, LightPassage[] passages, CancellationToken token)
    {
        int LockedCell(WardrobeTiming m)
        {
            var source = sources[m.Source - 1];
            if (source.Cell > 0 || source.Origin != "approved") return source.Cell;
            return LightDetailMoment.Bound(draft.DetailMoments, cardId, source.Text, m.Quote, passages)?.Cell ?? 0;
        }
        var assigned = actions.Select(m =>
        {
            int locked = LockedCell(m);
            return locked > 0 ? m with { Cell = locked } : m;
        }).ToArray();
        if (assigned.Any(m => m.Cell < 1 || m.Cell > cells.Length)) throw Invalid();
        var open = assigned.Select((action, i) => new { key = "a" + (i + 1), action, index = i })
            .Where(x => LockedCell(x.action) == 0).ToArray();
        if (open.Length == 0 || passages.Length == 0) return assigned;
        var schema = Obj(open.Select(x => (x.key, (object)Number(0, passages.Length))).ToArray());
        var (matches, _) = await Ask("""
            Find the exact story passage for each approved clothing action. Return its passage NUMBER,
            or zero if none. Read the FULL source for place and trigger, even when quote is abbreviated.
            If the change is omitted in prose but the location or trigger is unique, pick THAT passage.
            Compare trigger, place, amount and which item moves. A similar gesture,
            observation, prior state or subsequent consequence is NOT the same action.
            """, Encode(new
        {
            actions = open.Select(x => new { x.key, x.action.Item, x.action.Quote, x.action.Motion,
                source = sources[x.action.Source - 1].Text }),
            passages = passages.OrderBy(p => p.Number).Select(p => new { p.Number, p.Text })
        }), schema, 350 + open.Length * 32, LightRules.Staging, raw =>
        {
            var indexed = Read<Dictionary<string, int>>(raw);
            if (open.Any(x => !indexed.TryGetValue(x.key, out var value) || value < 0 || value > passages.Length))
                throw Invalid();
            return indexed;
        }, token);
        foreach (var x in open)
            if (passages.FirstOrDefault(p => p.Number == matches[x.key]) is { } p)
                assigned[x.index] = x.action with { Cell = p.Cell };
        return assigned;
    }
}
