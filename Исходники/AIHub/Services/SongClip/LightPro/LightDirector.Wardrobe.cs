using System.IO;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    private sealed record WardrobeReply(Piece[] Pieces);
    private sealed record Piece(int Layer, string Item, string Identity, string Fit, string Visibility, string Coverage = "");

    private const string Dress = """
        List the clothes of ONE specific person at the very START of the story. Other people do not share these items.
        All output values must be in ENGLISH, translate them fully even if all the input is in another language.
        Use every numbered layer once (layer = its number). An accepted answer defines the real item and supersedes
        the tentative name or appearance. Do not list the same item twice. Also list visible signature garments
        on this person's card not already covered by numbered layers (layer = 0). Group fixed accessories.
        Include a garment or fastener that the author explicitly changes later in its original undamaged form.
        No garments in the material means empty pieces. Do not invent clothes. Preserve how the layers overlap.
        Item is a unique short English noun of 1-3 words (e.g. coat, polo shirt). Never put long descriptions,
        colors or a list of parts in item. Identity is a compact fixed description including the item, cut,
        material, color, lacing, ties, bow, trim and fasteners WHERE specified. Retain the colors of the
        fastenings and trim themselves. For a fastening that will move, describe its initial attachment.
        Preserve what the garment covers. Translate the cut, not just a similar-sounding label. For instance
        митенки are fingerless gloves with fingertips uncovered, whereas варежки are closed mittens.
        A pinafore dress is not an apron. Include such details only when supported by this person's material.
        Fit describes the actual starting position on the body, tight or loose, which part is visible
        and what covers the rest. For each visible portion specify physical landmarks, not only its name.
        For example long fitted sleeves under a sleeveless dress cover both arms from shoulders to wrists.
        Include where the fabric lies in relation to other layers in identity, not only the item name.
        For a fully covering base layer specify the continuous fabric from the collar to the outer
        neckline as well as sleeve coverage. If a coat covers the sleeves only cuffs may be visible.
        Distinguish a closed front from an opening between separate pieces. Use each layer's real fabric and
        color. Never turn a sleeve into a bare arm or a visible cuff into a whole new garment.
        For any explicitly numbered layer use the coverage field for the surface between its visible
        edges. If a closed high-neck shirt lies beneath an open jacket, for example, the shirt's fabric
        fills the front from the collar down to the opening of the jacket. Use the actual garments,
        their colors and the visible landmarks. Use one compact phrase of at most 130 characters.
        Keep it complete. List each numbered piece only once. For hidden or unnumbered pieces leave coverage empty.
        Only describe coverage implied by the supplied cut or explicitly requested by the author.
        Never use a visibility label for fit. Visibility = shown, partly or hidden. An edge, collar, sleeve or cuff that
        sticks out from under another item counts as partly. Hidden means absolutely nothing of this piece can
        be seen anywhere on screen in the initial state. Never include motion, subsequent damage
        or future states in identity or fit. Action timing is handled separately.
        """;

    internal async Task DressAsync(LightProduction state, Board.Cell[] cells, CancellationToken token)
    {
        if (state.Wardrobe != null) return;
        var outfits = new List<LightWardrobe>();
        for (int i = 0; i < Materials.Cards.Count; i++)
        {
            var card = Materials.Cards[i];
            if (card.Category is not ("performer" or "character" or "crowd" or "creature") || card.Empty) continue;
            var layers = card.Wardrobe.ToArray();
            if (layers.Length == 0 && card.Description.Length == 0 && card.Keep.Length == 0
                && card.Events.Count == 0 && card.Target.Length == 0) continue;
            report(.115, l("LightPro.Detail.Wardrobe"));
            var notes = card.Events.Select(e => new { e.Action, e.Result }).ToArray();
            var piece = Obj(("layer", Number(0, layers.Length)), ("item", Text(2, 52)), ("identity", Text(4, 225)),
                ("visibility", Choice("shown", "partly", "hidden")), ("fit", Text(5, 145)), ("coverage", Text(0, 195)));
            var schema = Obj(("pieces", new { type = "array", items = piece,
                minItems = layers.Length, maxItems = layers.Length + 5 }));
            var (items, _) = await Ask(Dress, Encode(new
            {
                card.Name, card.Keep, card.Role, card.Target, card.Description, notes,
                layers = layers.Select((layer, n) => new { number = n + 1, item = layer.ForDirector() }),
                draft.Idea, draft.Correction, author = draft.Decisions.Select(d => d.Answer),
                approved = draft.Resolutions.Where(d => d.CardId == card.Id)
            }), schema, 1500 + 240 * layers.Length, LightRules.Staging, raw =>
            {
                var pieces = Read<WardrobeReply>(raw).Pieces;
                if (!pieces.Where(p => p.Layer != 0).Select(p => p.Layer).Order()
                    .SequenceEqual(Enumerable.Range(1, layers.Length)) ||
                    pieces.DistinctBy(p => LightCue.Normal(p.Item.Split(',', 2)[0])).Count() != pieces.Length) throw Invalid();
                return pieces.Select(p =>
                {
                    var file = p.Layer > 0 ? layers[p.Layer - 1].File : "";
                    var photo = file.Length == 0 ? 0 : Array.FindIndex(Pictures, picture =>
                        string.Equals(picture.File, file, StringComparison.OrdinalIgnoreCase)) + 1;
                    if (photo == 0 && file.Length != 0) throw new InvalidDataException(SongClipReferences.Invalid);
                    if (p.Visibility is not ("shown" or "partly" or "hidden")) throw Invalid();
                    var item = p.Item.Split(',', 2)[0].TrimEnd(' ', '/', ';', ':', '-');
                    if (!EnglishText(item + " " + p.Identity + " " + p.Fit + " " + p.Coverage)) throw Invalid();
                    var fit = p.Fit.Trim();
                    if (fit.ToLowerInvariant() is "shown" or "visible" or "fully shown" or "fully visible")
                        fit = "worn as in the original outfit";
                    if (p.Visibility == "partly" && fit.ToLowerInvariant() is "partly" or "partly shown" or "partially visible")
                        throw Invalid();
                    if (p.Layer > 0 && p.Visibility != "hidden" && p.Coverage is { Length: >= 195 }) throw Invalid();
                    if (p.Layer > 0 && p.Visibility != "hidden" && !string.IsNullOrWhiteSpace(p.Coverage) &&
                        !LightCue.Contains(fit + " " + p.Identity, p.Coverage))
                        fit = fit.TrimEnd('.', ' ') + ", " + p.Coverage.Trim();
                    return new LightWardrobe(i + 1, item, p.Identity, fit, p.Visibility != "hidden", photo, []);
                }).ToArray();
            }, token);
            if (items.Length == 0) continue;
            items = await CompleteConstructionAsync(card, items, token);
            // Establish the cut once, before dating any changes or describing later damage.
            var catalog = items.Select(w => w.Consolidate()).ToArray();
            outfits.AddRange(await ScheduleWardrobeAsync(state, cells, card, catalog, token));
        }
        state.Wardrobe = outfits.ToArray();
        save();
    }
}
