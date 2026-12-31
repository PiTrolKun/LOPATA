using System.IO;
using System.Text.Json;

namespace AIHub.Services.SongClip;

internal sealed partial class LightRoom
{
    private async Task<string> ItemLabelAsync(string name, CancellationToken token)
    {
        if (InInterfaceLanguage(name)) return name;
        var result = await AskAsync(SystemText(
            "Translate this short item label alone. Name the garment or object in a few words. Keep any ambiguity."),
            JsonSerializer.Serialize(new { label = name }, Json), Obj(("label", Str(80))), 140,
            LightRules.Dialogue, token, r => InInterfaceLanguage(Require(r, "label")));
        return Require(result, "label");
    }

    private async Task<(string Moment, string Advice)?> DescribeChangeAsync(object context, string need,
        string item, string outer, string evidence, Func<string, string> label, CancellationToken token)
    {
        bool limit = need.Contains("limit", StringComparison.OrdinalIgnoreCase);
        bool fit = need.Contains("fit", StringComparison.OrdinalIgnoreCase);
        bool describe = need.Contains("look", StringComparison.OrdinalIgnoreCase) || need == "object";
        var request = JsonSerializer.Serialize(new { context, item, outer, evidence, missing = need }, Json);
        var instruction = """
            Check ONE suggested clarification. Classify the literal item named "item" BEFORE writing anything.
            garment = a worn thing seen on screen with unresolved details.
            prop = a physical object whose identity or visible contents matter to the plot.
            anatomy = a body part, even if it is revealed by a garment. Do not treat it as clothing.
            hidden = actually not revealed. unnecessary = already decided, incidental or invented.
            For anatomy, hidden or unnecessary give empty strings. Do not turn skin into a layer.
            For a garment or prop keep each field to ONE brief plain sentence addressed to the author.
            In moment use only what is explicit in the short "evidence" phrase. If it says only when a layer
            can be seen, describe only that view. No new location, interaction or motion. No dangling "when"
            clauses. Use at most 18 words.
            No shot types, angle, POV or jargon. For a prop ask the precise question about the missing content.
            In advice give ONE concrete finished choice in the present tense. State exactly what is visible.
            Start with the item and its appearance. Never address the author as "you" in advice or position.
            For a garment state what is already worn underneath, never ask the actor to put something on.
            Make sure the suggestion actually covers the area that a viewer will see. Consider every visible
            edge mentioned in the brief, front and back. Where more than one edge could become visible, choose
            a single matching outfit covering them all. Do not invent a separate exposed body part.
            For a prop choose one actual object or individual detail. Use fewer than 15 words per sentence.
            Do not include movement, opportunities to change, alternative wording or camera instructions.
            If there is a position field, it states how snugly the item fits and how it layers with other clothes.
            If asked for boundary, choose how far the OUTER garment alone can move. A trim width (edge),
            one finger (slight) or two fingers (clear). Use the smallest suitable range. Respect the author's intent.
            Keep people clothed. No alternatives, commands, requests or placeholders.
            """;
        var kind = new { type = "string", @enum = new[] { "garment", "prop", "anatomy", "hidden", "unnecessary" } };
        const int cap = 235;
        var shape = new List<(string, object)> { ("kind", kind), ("moment", Str(cap)) };
        if (describe) shape.Add(("advice", Str(cap)));
        if (fit) shape.Add(("position", Str(cap)));
        if (limit) shape.Add(("boundary", new { type = "string", @enum = new[] { "edge", "slight", "clear" } }));
        for (int attempt = 0; attempt < 2; attempt++)
        {
            var value = await AskAsync(SystemText(instruction), request, Obj(shape.ToArray()), 600, LightRules.Dialogue, token);
            if (Read(value, "kind") != (need == "object" ? "prop" : "garment")) return null;
            // A schema-capped response can end mid-word. Retain one complete sentence, or retry.
            string Sentence(string key)
            {
                string text = Read(value, key).Trim();
                var end = System.Text.RegularExpressions.Regex.Match(text, @"(?<=[.!?])\s+");
                if (end.Success) return text[..end.Index];
                return text.Length >= cap - 1 && !".!?".Contains(text[^1]) ? "" : text;
            }
            var moment = Sentence("moment");
            if (need != "object" && (moment.StartsWith("Когда ", StringComparison.OrdinalIgnoreCase) ||
                moment.StartsWith("When ", StringComparison.OrdinalIgnoreCase)))
                moment = moment.TrimEnd(' ', '.', ',') + ", " + label("context").ToLowerInvariant();
            var parts = shape.Skip(2).Where(x => x.Item1 != "boundary")
                .Select(x => Sentence(x.Item1)).Distinct().ToList();
            if (limit)
            {
                // A moving outer item and the newly visible layer have different owners of motion.
                // Keep the item from the source, and let the director choose the extent of this proposal.
                var target = outer.Length > 0 ? await ItemLabelAsync(outer, token)
                    : need == "limit" ? item : label("outer");
                var amount = Read(value, "boundary") switch
                {
                    "edge" => "edge", "clear" => "clear", _ => "slight"
                };
                parts.Add(string.Format(label(amount), target));
            }
            static string SentenceCase(string part)
            {
                string text = part.TrimEnd(' ', '.');
                return text.Length == 0 || !char.IsLower(text[0]) ? text
                    : char.ToUpperInvariant(text[0]) + text[1..];
            }
            var advice = string.Join(". ", parts.Select(SentenceCase)) + ".";
            if (moment.Length > 5 && parts.All(t => t.Length > 3) && parts.Append(moment).All(t =>
                    LightRules.InterfaceNote(t, russian))
                && advice.IndexOfAny(['[', ']', '<', '>', '?', '{', '}']) < 0 &&
                !System.Text.RegularExpressions.Regex.IsMatch(advice, @"\b(или|либо|or|уточните|например|e\.g)\b",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                return (moment, advice);
            instruction += "\nChoose ONE specific, finished answer. Fill every field in the interface language. No jargon.";
        }
        throw new InvalidDataException("LightPro.ShortReply");
    }
}
