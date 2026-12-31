using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // Do this once per owner, before the schedule. A summary such as "with
    // ribbons" can lose where they are, what they form and how they attach.
    private const string InspectConstruction = """
        Extract the construction details of ONE person's clothes from the original text.
        The wardrobe is a list of identifiers ONLY. Do not treat any feature as already recorded, even
        if it is in an item name. Read every sentence. List the individual details for each item:
        decorative knots and bows, pockets, fastenings, cutouts, lacing and where it runs, patterns,
        patches, trim. A ribbon, a ribbon bow and a line of lacing are different details. Name each
        structure as well as its color, material and exact location. If the same feature occurs on
        more than one side include all the locations. List once, under the item it actually belongs to.
        Copy the exact continuous original words for each feature into evidence, in their original
        language. In detail translate JUST that feature into a compact English noun phrase (under 85
        characters). For example 'brass buckles at both cuffs'. Use the most specific description.
        Approved clarifications take precedence. No general descriptions, pose, fit, actions, damage,
        body descriptions, invented features or new items. Only if no details exist return an empty list.
        """;
    private sealed record ConstructionReply(ConstructionDetail[] Additions);
    private sealed record ConstructionDetail(string Item, string Evidence, string Detail);

    private static string WithoutFasteners(string words) => Regex.Replace(words,
        @"\b(?:zippers?|zips?|buttons?|fasteners?|fastenings?)\b", "", RegexOptions.IgnoreCase);

    internal async Task<LightWardrobe[]> CompleteConstructionAsync(
        LightCard card, LightWardrobe[] items, CancellationToken token)
    {
        if (items.Length == 0 || !card.Wardrobe.Any() && card.Events.Count == 0) return items;
        var approved = draft.Resolutions.Where(d => d.CardId == card.Id).Select(x => x.Answer).ToArray();
        var original = card.Wardrobe.SelectMany(v => new[] { v.Look, v.Description, v.Initial })
            .Prepend(card.Description).Append(card.Target).Where(x => !string.IsNullOrWhiteSpace(x)).Distinct().ToArray();
        if (original.Length == 0 && approved.Length == 0) return items;
        var record = Obj(("item", new { type = "string", @enum = items.Select(i => i.Item).ToArray() }),
            ("evidence", Text(2, 175)), ("detail", Text(2, 112)));
        var (additions, _) = await Ask(InspectConstruction, Encode(new
        {
            original, approved, wardrobe = items.Select(i => i.Item)
        }), Obj(("additions", new { type = "array", items = record, maxItems = 12 })),
            1400, LightRules.Staging, raw => Read<ConstructionReply>(raw).Additions, token);

        return items.Select(i =>
        {
            string identity = i.Identity;
            foreach (var addition in additions.Where(a => a.Item == i.Item))
            {
                var quote = addition.Evidence.Trim();
                var detail = addition.Detail.Trim().TrimEnd('.', ',', ' ');
                if (LightCue.Normal(quote).Length < 3 || !original.Concat(approved).Any(s => LightCue.Contains(s, quote))
                    || LightRoom.PositionAction(WithoutFasteners(quote)) || detail.Length is < 2 or >= 112 ||
                    !EnglishText(detail) || detail.IndexOfAny(['\r', '\n', '<', '>', '{', '}']) >= 0 ||
                    // Fasteners themselves are allowed. A fit change is not.
                    MayChangeFit(WithoutFasteners(detail)) ||
                    LightCue.Contains(identity + " " + i.Fit, detail) || identity.Length + detail.Length + 2 > 350) continue;
                identity = identity.TrimEnd('.', ',', ' ') + ", " + detail;
            }
            return identity == i.Identity ? i : i with { Identity = identity };
        }).ToArray();
    }
}