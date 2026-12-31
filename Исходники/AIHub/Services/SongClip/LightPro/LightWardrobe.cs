using System.Text.RegularExpressions;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Services.SongClip;

// Absolute frame numbers survive camera cuts, merges, edits and reopening the project.
internal sealed record LightWearMove(int At, string Motion, string After, bool Visible, string NewLook, string Evidence);
internal sealed record LightWardrobe(int Card, string Item, string Identity, string Fit, bool Visible, int Reference,
    LightWearMove[] Changes)
{
    // Normalize only fresh descriptions. Reopening an approved script must never rewrite it.
    internal LightWardrobe Consolidate()
    {
        var fit = Fit;
        // The stated cut already establishes which part is open. Don't extend a
        // fingerless glove to the fingertips in a second, generic description.
        if (Regex.IsMatch(Item + " " + Identity, @"\bfingerless (?:gloves?|mitts?)\b", RegexOptions.IgnoreCase))
            fit = Regex.Replace(fit, @"\bfrom (?:the )?wrists? (?:up )?to (?:the )?fingertips?\b",
                "at the wrists, fingertips uncovered", RegexOptions.IgnoreCase);

        // A feature may have been identified twice, once without the material.
        // Match both the feature and its location. Two different cuffs stay separate.
        var parts = Identity.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var restated = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts)
        {
            var match = Regex.Match(part, @"^(.+?) with .+? ((?:on|at|along|down) .+)$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
            if (match.Success) restated.Add(match.Groups[1].Value + " " + match.Groups[2].Value);
        }
        var identity = parts.Any(restated.Contains)
            ? string.Join(", ", parts.Where(p => !restated.Contains(p))) : Identity;
        return identity == Identity && fit == Fit ? this : this with { Identity = identity, Fit = fit };
    }

    internal LightWearView? During(int first, int afterLast)
    {
        var visible = Visible;
        var fit = Fit;
        var identity = Identity;
        int photo = Reference;
        foreach (var move in Changes.Where(m => m.At < first))
        {
            visible = move.Visible;
            fit = move.After;
            if (move.NewLook.Length > 0) { identity = move.NewLook; photo = 0; }
        }
        var moves = Changes.Where(m => first <= m.At && m.At < afterLast).ToArray();
        if (!visible && moves.All(m => !m.Visible)) return null;
        return new(Card, Item, identity, visible ? fit : "", photo, moves);
    }

    internal static LightWearView[] In(LightProduction state, double start, double end) =>
        (state.Wardrobe ?? []).Select(w => w.During(Board.Snap(start), Board.Snap(end))).OfType<LightWearView>().ToArray();

    // Old notes used movement sentences as property names. A typed garment now owns its
    // position. Leave other people's facts, object locations and plot consequences alone.
    private static readonly Regex Garment = new(
        @"\b(?:attire|outfit|garments?|wardrobe|costume|clothes|clothing|dress|skirt|blouse|shirts?|sleeves?|sweater|pants|trousers|vest|shoe[s]?|boots?|coat|jacket|hood|blazer|poncho|cape|belt|hat|mittens?|gloves?|scarf|bra|slip|underwear|lingerie|straps?|hem|neckline|zipper|bodice|buckle|lapel|collar|cuff[s]?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    private static readonly Regex GenericPosition = new(
        @"\b(?:attire|outfit|garments?|wardrobe|costume|clothes|clothing|straps?|hem|neckline|zipper|bodice|buckle|lapel|collar|cuffs?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool RefersToClothing(string text, LightWearView[] visible) =>
        visible.Length > 0 && NamesGarment(text, visible);

    internal static bool NamesGarment(string text, LightWearView[] visible) =>
        Garment.IsMatch(text) || visible.Any(w => LightCue.Contains(text, w.Item));

    internal static bool Owns(LightProduction state, LightProMaterials materials, SongClipReference[] pictures,
        string entity, string property)
    {
        if (state.Wardrobe is not { Length: > 0 } pieces) return false;
        var key = entity.Trim();
        string? file = key.StartsWith("ref", StringComparison.OrdinalIgnoreCase) && int.TryParse(key.AsSpan(3), out int n)
            && n > 0 && n <= pictures.Length ? pictures[n - 1].File : null;
        string field = property.Replace('_', ' ');
        var wearers = pieces.Where(w => w.Card >= 1 && w.Card <= materials.Cards.Count)
            .GroupBy(w => w.Card).Where(group =>
            {
                var card = materials.Cards[group.Key - 1];
                return file != null ? card.AllFiles.Contains(file, StringComparer.OrdinalIgnoreCase)
                    : key.Equals(card.Name, StringComparison.OrdinalIgnoreCase)
                        || group.Any(g => LightCue.Normal(key) == LightCue.Normal(g.Item));
            }).Take(2).ToArray();
        if (wearers.Length != 1) return false;
        foreach (var piece in wearers[0])
        {
            if (LightCue.Contains(field, piece.Item) || LightCue.Normal(key) == LightCue.Normal(piece.Item)) return true;
            var description = piece.Item + " " + piece.Identity + " " + piece.Fit;
            if (Garment.Matches(field).Any(m => LightCue.Contains(description, m.Value))) return true;
        }
        // Unqualified notes for an outfit or one of its fastenings have no separate item key.
        if (GenericPosition.IsMatch(field)) return true;
        return false;
    }
}

internal sealed record LightWearView(int Card, string Item, string Identity, string Fit, int Reference, LightWearMove[] Moves)
{
    // The full supporting passage may describe a much later change too. Keep it
    // for the project audit and send only the active state to each shot.
    internal object Direction() => new
    {
        Card, Item, Identity, Fit,
        moves = Moves.Select(m => new { m.At, m.Motion, m.After, m.Visible, m.NewLook })
    };

    internal string Instruction(string subject, int start)
    {
        var startPose = Fit.Length == 0 ? "initially concealed" : Fit;
        var lines = new List<string> { $"{subject} — {Identity.TrimEnd('.', ' ')}, {startPose.TrimEnd('.', ' ')}" };
        if (Moves.Length == 0) lines.Add("Keep this fit unchanged");
        foreach (var change in Moves)
        {
            var when = change.At == start ? "Once" :
                FormattableString.Invariant($"Once at {(change.At - start) / 24d:0.###} seconds");
            lines.Add($"{when}, {change.Motion.TrimEnd('.', ' ')}");
            if (change.NewLook.Length != 0) lines.Add("From then on use " + change.NewLook.TrimEnd('.', ' '));
            lines.Add(change.Visible ? "Then hold this position — " + change.After.TrimEnd('.', ' ') : "It stays out of view");
        }
        return string.Join(". ", lines);
    }
}
