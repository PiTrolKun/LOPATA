using System.IO;
using System.Text.Json;

namespace AIHub.Services.SongClip;

internal sealed partial class LightRoom
{
    private const string DetailInstructions = """
        Audit continuity in two lists. Return EMPTY arrays when nothing meets the criteria.
        In garments list ONLY clothes that shift, or a garment REVEALED under another. First read the whole
        initial idea for intermittent glimpses and loose clothing. Body parts are NEVER garments. Name the
        actual fabric item underneath, even for an occasional glimpse. When a covered item stays hidden,
        omit it. Record the first visible change, not the most dramatic ending. No general styling questions.
        revealOnShift = an outer garment moves while worn and reveals a layer. Name the INNER layer in item
        and the actual moving garment in outer. Do not ask a separate shift question for this same garment.
        For a removal use the removed item in outer. For all other garments leave outer empty.
        reveal = the top layer comes OFF completely. Name the garment or unspecified clothing underneath.
        shift = only fit changes. Include it only if how far it can shift visibly matters to the story.
        In objects include ONLY a non-clothing reveal or conflict whose exact appearance or identity matters
        to understanding the plot. Reading, carrying, touching or using an ordinary object is insufficient.
        For example a find shown in close-up that makes the hero leave is critical, an everyday tool is not.
        Never include people or clothes among objects. Do not invent actions, clothes, nudity or objects.
        No actual visible changes means both arrays MUST BE EMPTY. Never ask about invisible socks, skin,
        a body part, a routine prop or a letter just being read. Include the missing details of a new
        layer seen under a garment, even when the main reference only shows the outer outfit.
        Include a fully specified reveal with its known facts. List the FIRST relevant moment, not a series
        of repeats. Check the original idea for earlier changes even if the finale is more dramatic.
        Use the numbered source of the action. Copy its exact short continuous phrase in evidence.
        Use the owner's card number for a worn item, actual object card or zero for a separate object,
        and layer number only for an existing layer. Name the newly seen item in the interface language.
        For each field below, QUOTE the exact supplied words proving each fact, or give an empty string.
        look: basic known appearance of the newly revealed item (or the specific contents of the prop).
        Only a color, material, cut or other distinct characteristic is valid proof. The generic name alone
        (e.g. shirt or underwear) is NEVER a known look. Do not repeat the name in this field.
        fit: how THAT item sits on the character. Everyday words like close-fitting or loose suffice.
        limit: how FAR the outer item can move while worn. Do not ask for a limit when fully removed.
        A known basic appearance and fit suffice. No finer shade, weave, collar or precise dimensions needed.
        Only use plan, material, observations, decisions and resolutions as proof, not invented story details.
        Check a new story for newly required reveals. A prior answer remains final unless contradicted.
        For a new conflict quote the exact new evidence in conflict, otherwise empty.
        """;

    internal string DetailKey(int step) => SongClipMontageProtocol.Hash(new
    {
        step, russian, Draft.Idea, Draft.Correction, Draft.Decisions, materialNotes = Draft.Materials.Correction,
        Draft.Materials.Cards, Draft.PropDetails, story = step == 10 ? Draft.Story : ""
    });

    internal async Task<bool> CheckDetailsAsync(int step, CancellationToken token)
    {
        var key = DetailKey(step);
        if (Draft.DetailCheck is { } known && known.Step == step && (known.Key == key || known.Key == ""))
            return known.Questions.Length != 0;
        var cards = Draft.Materials.Cards;
        var story = step == 10 ? Draft.Story : "";
        var change = step == 10 ? Draft.History.LastOrDefault(x => x.Kind == "story.change")?.Text ?? "" : "";
        var authored = new[] { Draft.Idea, Draft.Correction, Draft.Materials.Correction, change }
            .SelectMany(t => System.Text.RegularExpressions.Regex.Split(t ?? "", @"(?<=[.!?])\s+|\r?\n+"))
            .Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        var inputs = authored
            .Concat(Draft.Decisions.Select(d => d.Answer))
            .Concat(cards.SelectMany(c => new[] { c.Target, c.Keep, c.Role, c.Description }
                .Concat(c.Events.SelectMany(e => new[] { e.Action, e.Result }))
                .Concat(c.Wardrobe.SelectMany(l => new[] { l.Allowed, l.Initial, l.Fit, l.Over, l.Look, l.Description, l.Resolution?.Answer ?? "" }))))
            .Where(s => !string.IsNullOrWhiteSpace(s)).ToArray();
        if (inputs.Length == 0 && story.Length == 0)
        {
            Draft.DetailCheck = new(step, key, []);
            return false;
        }
        var cast = cards.Select((c, i) => new
        {
            card = i + 1, c.Name, c.Category, c.Role, c.Keep, c.Target, c.Events, observed = c.Description,
            layers = (c.Layers ?? []).Select((l, n) => new { layer = n + 1, item = l.ForDirector() })
        });
        var sources = inputs.Append(story).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
        var context = new
        {
            plan = sources.Select((text, i) => new { source = i + 1, text,
                origin = text == story ? "generated story" : "author and materials" }),
            cast, resolved = Draft.Resolutions, mainBrief = Draft.Idea
        };
        var body = JsonSerializer.Serialize(context, Json);
        var index = new { type = "integer", minimum = 0 };
        var type = new { type = "string", @enum = new[] { "revealOnShift", "reveal", "shift" } };
        var item = new { type = "string", minLength = 3, maxLength = 68 };
        var shape = Obj(("source", new { type = "integer", minimum = 1, maximum = sources.Length }),
            ("evidence", Str(175)), ("type", type), ("item", item), ("outer", Str(68)), ("card", index), ("layer", index),
            ("look", Str(120)), ("fit", Str(100)), ("limit", Str(90)), ("conflict", Str(140)));
        var prop = Obj(("source", new { type = "integer", minimum = 1, maximum = sources.Length }),
            ("evidence", Str(175)), ("type", new { type = "string", @enum = new[] { "object" } }),
            ("item", item), ("card", index), ("whyCritical", Str(130)),
            ("look", Str(120)), ("conflict", Str(140)));
        static IEnumerable<JsonElement> Changes(JsonElement r) =>
            r.GetProperty("garments").EnumerateArray().Concat(r.GetProperty("objects").EnumerateArray());
        async Task<JsonElement> Audit(string prompt) => await AskAsync(SystemText(DetailInstructions), prompt,
            Obj(("garments", Arr(shape, 4)), ("objects", Arr(prop, 3))), 1900, LightRules.DetailReview, token);
        var result = await Audit(body);
        JsonElement[]? authoredChanges = null;
        bool OnlyInStory(JsonElement item) => story.Length > 0 && Read(item,"type") == "revealOnShift" &&
            Read(item,"conflict").Length == 0 && LightCue.Contains(story, Read(item,"evidence")) &&
            !inputs.Any(s => LightCue.Contains(s, Read(item,"evidence"))) &&
            !inputs.Any(s => LightCue.Contains(s, Read(item,"item")));
        if (inputs.Length > 0 && Changes(result).Any(OnlyInStory))
        {
            var withoutStory = JsonSerializer.Serialize(new
            {
                plan = context.plan.Where(p => p.origin != "generated story"), cast, context.resolved, context.mainBrief
            }, Json);
            authoredChanges = Changes(await Audit(withoutStory)).ToArray();
        }
        LocalizationService? labels = null;
        string AskFor(string part)
        {
            if (labels == null)
            {
                labels = new LocalizationService();
                labels.Load(russian ? "ru" : "en");
            }
            return labels.T("LightPro.Detail.Need" + char.ToUpperInvariant(part[0]) + part[1..]);
        }
        var questions = new List<LightInquiry>();
        var covered = Draft.Resolutions.Where(x => x.Outer.Length != 0).ToList();
        foreach (var proposed in Changes(result).OrderBy(q => Read(q, "type") == "shift"))
        {
            var q = OnlyInStory(proposed) ? AuthorReveal(authoredChanges, proposed, inputs) ?? proposed : proposed;
            var n = q.GetProperty("source").GetInt32();
            var evidence = Read(q, "evidence");
            var conflict = Read(q, "conflict");
            if (LightCue.Normal(evidence).Length < 3 || !sources.Any(t => LightCue.Contains(t, evidence)))
            {
                if (n < 1 || n > sources.Length || sources[n - 1].Length > 230) continue;
                evidence = sources[n - 1];
            }
            bool Supplied(string key) => Read(q, key) is { Length: > 1 } quote &&
                inputs.Any(x => LightCue.Contains(x, quote));
            var changeType = Read(q, "type");
            if (changeType == "reveal" && DamageOnly(evidence, Require(q, "item"))) continue;
            var name = await ItemLabelAsync(Require(q, "item"), token);
            var outer = q.TryGetProperty("outer", out _) ? Read(q, "outer") : "";
            bool missingLook = !Supplied("look") || LightCue.Normal(Read(q, "look")) == LightCue.Normal(name);
            bool missingFit = changeType != "object" && !Supplied("fit");
            bool limited = (changeType is "shift" or "revealOnShift") &&
                (!Supplied("limit") || !Extent(Read(q, "limit")));
            var part = changeType switch
            {
                "object" => missingLook ? "object" : "",
                "shift" => limited ? "limit" : "",
                _ => (missingLook ? "look" : "") + (missingFit ? "Fit" : "") + (limited ? "Limit" : "")
            };
            if (part.Length == 0 && conflict.Length == 0) continue;
            if (part.Length == 0) part = changeType == "object" ? "object" : "look";
            part = char.ToLowerInvariant(part[0]) + part[1..];
            var kind = part == "object" ? "prop" : "layer";
            var id = q.GetProperty("card").GetInt32();
            var card = id > 0 && id <= cards.Count ? cards[id - 1] : null;
            bool Person(LightCard c) => c.Category is "performer" or "character" or "crowd" or "creature";
            if (kind == "layer" && (card == null || !Person(card)))
            {
                var people = cards.Where(Person).ToArray();
                card = people.Length == 1 ? people[0] : null;
            }
            if (kind != "layer" && card != null && Person(card)) continue;
            var layer = kind == "layer" ? card?.Layers?.ElementAtOrDefault(q.GetProperty("layer").GetInt32() - 1) : null;
            var prior = layer?.Accepted ?? Draft.Resolutions.FirstOrDefault(x =>
                x.CardId == (card?.Id ?? "") && (LightCue.Normal(x.Item) == LightCue.Normal(name)
                    || LightCue.Contains(x.Evidence, evidence) || LightCue.Contains(evidence, x.Evidence)));
            if (prior != null && (LightCue.Normal(conflict).Length < 4 || LightCue.Contains(prior.Evidence, conflict)
                || !inputs.Append(story).Any(t => LightCue.Contains(t, conflict)))) continue;
            if (questions.Any(x => x.CardId == (card?.Id ?? "") &&
                (LightCue.Normal(x.Item) == LightCue.Normal(name) || x.Evidence == evidence))) continue;
            if (changeType == "shift" && (covered.Any(x => x.CardId == (card?.Id ?? "") &&
                    SameGarment(x.Outer, name) && (LightCue.Normal(conflict).Length < 4 ||
                    LightCue.Contains(x.Evidence, conflict) || !sources.Any(t => LightCue.Contains(t, conflict))))
                || questions.Any(x => x.CardId == (card?.Id ?? "") && SameGarment(x.Outer, name)))) continue;
            if (await DescribeChangeAsync(context, part, name, outer, evidence, AskFor, token) is not { } choice) continue;
            var (moment, advice) = choice;
            if (kind == "layer")
            {
                int end = moment.IndexOfAny(['.', '!', '?']);
                if (end > 0) moment = moment[..(end + 1)];
                if (moment.EndsWith('?')) moment = string.Format(AskFor("moment"), name);
                var request = changeType == "reveal" && part == "lookFit" ? "upperFit" : part;
                // Quote a short instruction when available. A free retelling can add an action that
                // the author never requested and pass it to the story with the accepted answer.
                var passage = evidence.Length >= 32 && LightRules.InterfaceNote(evidence, russian)
                    ? evidence : sources.FirstOrDefault(x => x.Length <= 125 && x.Contains(evidence, StringComparison.OrdinalIgnoreCase))
                    ?? evidence;
                if (LightRules.InterfaceNote(passage, russian) && passage.Length <= 175)
                    moment = string.Format(AskFor("passage"), passage.Trim().TrimEnd('.', ' '));
                else
                    moment = moment.TrimEnd(' ', '.', ':') + ". " + AskFor("context");
                moment += " " + AskFor(request);
            }
            else if (!moment.EndsWith('?')) moment = moment.TrimEnd(' ', '.', ':') + ". " + AskFor("object");
            questions.Add(new(kind, card?.Id ?? "", layer?.Id ?? "", name, evidence, moment, advice)
                { Outer = changeType == "revealOnShift" ? outer : "" });
        }
        token.ThrowIfCancellationRequested();
        if (key != DetailKey(step)) throw new OperationCanceledException(token);
        Draft.DetailCheck = new(step, key, questions.ToArray());
        Draft.Record("details.review", JsonSerializer.Serialize(new { step, questions }));
        if (step == 7 && Draft.Delegated)
        {
            while (Draft.Inquiry != null) Draft.ResolveDetail("", true);
            CompleteDetails(step);
        }
        if (Draft.Inquiry != null) Draft.Revoke();
        return Draft.Inquiry != null;
    }

    private static bool SameGarment(string outer, string name) => outer.Length != 0 &&
        (LightCue.Contains(outer, name) || LightCue.Contains(name, outer));

    internal void CompleteDetails(int step) => Draft.DetailCheck = new(step, DetailKey(step), []);
}
