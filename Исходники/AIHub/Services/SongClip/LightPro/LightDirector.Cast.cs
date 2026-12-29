using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    // The card index, the original picture number and H3's local picture slot are different.
    // Resolve against the source files. Only H3's adapter numbers the local picture slots.
    internal sealed record CastMember(int Card, int[] Images, string Name, string Alias, bool Character = true);
    internal sealed record Appearance(int Card, string Phrase);

    private CastMember[] Members(LightProduction state)
    {
        var pictures = Pictures;
        var rows = new List<CastMember>();
        for (int i = 0; i < Materials.Cards.Count; i++)
        {
            var c = Materials.Cards[i];
            var images = Enumerable.Range(1, pictures.Length)
                .Where(n => c.Files.Contains(pictures[n - 1].File, StringComparer.OrdinalIgnoreCase)).ToArray();
            if (images.Length == 0 || pictures[images[0] - 1].Direction?.Category is not
                ("performer" or "lead" or "support" or "creature" or "object")) continue;
            var role = state.Roles.FirstOrDefault(r => r.Index == images[0])?.Description ?? "";
            var name = c.Name.Trim();
            var alias = Regex.Match(role, @"^([A-Z][a-zA-Z'-]+(?: [A-Z][a-zA-Z'-]+){0,2})(?= (?:is|wears|has|plays|represents)\b|,)",
                RegexOptions.CultureInvariant).Value;
            if (alias is "He" or "She" or "It" or "This" or "The" || name.Length == 0) alias = "";
            rows.Add(new(i + 1, images, name, alias, pictures[images[0] - 1].Direction?.Category != "object"));
        }
        return rows.ToArray();
    }

    private static bool NamedInView(string text, string name)
    {
        if (name.Length < 2) return false;
        var match = Regex.Match(text, @"(?<![\p{L}\d])" + Regex.Escape(name) + @"(?![\p{L}\d])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return false;
        const RegexOptions flags = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
        return !Regex.IsMatch(text[..match.Index], @"\b(?:without|absence of|no sign of|unseen|off[ -]?screen|remembers|без|отсутствие)\s*$", flags)
            && !Regex.IsMatch(text[(match.Index + match.Length)..],
                @"^\s+(?:(?:is|remains|stays)\s+)?(?:absent|unseen|off[ -]?(?:screen|camera)|out of (?:frame|view)|не вид[ен]|за кадром)\b", flags);
    }

    internal static int[] ResolvePictures(CastMember[] cast, LightBeat beat, Appearance[] visible, int[] hidden,
        LightBeat? previous, bool replay = false)
    {
        var chosen = beat.Photos.ToHashSet();
        var english = $"{beat.Note.Moment} {beat.Note.Result}";
        var summary = $"{beat.Action} {beat.Result}";
        bool Named(string name, string text) => NamedInView(text, name) &&
            cast.Count(c => name.Equals(c.Name, StringComparison.OrdinalIgnoreCase)
                || name.Equals(c.Alias, StringComparison.OrdinalIgnoreCase)) == 1;
        // A bare photo array was sometimes copied verbatim to every beat of a page.
        // Ground named characters in THIS shot, not in the entire cast or the lyric.
        var pair = previous is not null && previous.Note.Plane == beat.Note.Plane &&
            Regex.IsMatch(english,
                @"\b(?:the pair|the couple|(?:the (?:two|embracing|cuddling|hugging)|both) (?:[a-z-]+ ){0,3}(?:figures|characters|creatures|people|lovers|performers|singers|silhouettes))\b",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)
            ? cast.Where(c => c.Character && c.Images.Intersect(previous.Photos).Any()).ToArray() : [];
        foreach (var member in cast)
        {
            var named = Named(member.Name, summary) || Named(member.Name, english) || Named(member.Alias, english);
            // A model can cite an exact piece of scenery (or raw material) as proof of
            // an actor. A named character needs their name, or a visible subject/part.
            var grounded = visible.Any(v => v.Card == member.Card && v.Phrase.Trim().Length >= 3
                && english.Contains(v.Phrase.Trim(), StringComparison.OrdinalIgnoreCase)
                && (!member.Character || member.Alias.Length == 0 || VisibleSubject.IsMatch(v.Phrase)));
            var returning = pair.Length == 2 && pair.Contains(member);
            if (hidden.Contains(member.Card) || !replay && member.Character && member.Alias.Length > 0
                && !named && !grounded && !returning)
            {
                chosen.ExceptWith(member.Images);
                continue;
            }
            if ((named || grounded || returning) && !member.Images.Any(chosen.Contains))
                chosen.Add(returning ? member.Images.First(previous!.Photos.Contains) : member.Images[0]);
        }
        if (chosen.Count > SongClipReferences.MaximumCount) throw Invalid();
        return chosen.Order().ToArray();
    }

    private static readonly Regex VisibleSubject = new(
        @"\b(?:wom[ae]n|m[ae]n|girl|boy|singer|vocalist|performer|figure|character|person|child|creature|animal|silhouette" +
        @"|head|face|mouth|hair|body|hand|arm|finger|leg|foot|feet|eye|lip|wing|paw|tail|shoulder|back|sleeve|glove|boot)s?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static bool MultipleViews(string description) => Regex.IsMatch(description,
        @"\b(?:(?:two|three|four|multiple|several|different|2|3|4)\s+(?:views|angles)|(?:два|двух|три|тр[её]х|четыр[её]х?|несколько|разных|2|3|4)\s+(?:вида|видов|ракурса|ракурсах|ракурсов|проекциях|проекции))\b" +
        @"|(?:анфас.{0,30}профиль.{0,40}(?:спин|сзади)|front.{0,30}(?:profile|side).{0,40}(?:back|rear))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal const string SheetCue = "All angles depict this same individual. Render one natural view";

    // View extraction must be opted into by the approved plan. Older plans (including
    // paused jobs) keep their exact previous image interpretation and receipt identity.
    internal static bool SingleView(SongClipReference picture, string prompt)
    {
        if (!prompt.Contains(SheetCue, StringComparison.Ordinal) ||
            picture.Direction is not { Category: "performer" or "lead" or "support" or "creature",
                CanDuplicate: false, Subjects: 1, Layout: "single" or "views", CountInFrame: "" or "1" } c) return false;
        if (c.Layout == "views") return c.Views == 3;
        return c.Reading != null && ThreeViewsOfOneSubject(c.Reading.Visible);
    }

    // "single" is also the default for an unclassified upload. Require independent
    // evidence of one identity before interpreting a transparent composition as a sheet.
    internal static bool ThreeViewsOfOneSubject(string visible)
    {
        const RegexOptions flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
        if (!Regex.IsMatch(visible,
            @"\b(?:(?:три|тр[её]х|3)\s+(?:вида|видов|ракурса|ракурсах|ракурсов|проекциях|проекции)|(?:three|3)\s+(?:views|angles))\b",
            flags)) return false;
        return Regex.IsMatch(visible,
            @"\b(?:од(?:ин|на|но|ного|ной)(?: и то(?:го|й) же)?\s+(?:женщин\w*|мужчин\w*|девушк\w*|человек\w*|фигур\w*|персонаж\w*|геро\w*|существ\w*|модел\w*)" +
            @"|(?:one|single|the same)\s+(?:woman|man|character|figure|person|creature|model|subject))\b", flags)
            && !Regex.IsMatch(visible,
                @"\b(?:групп\w*|разны[хе] (?:люд\w*|персонаж\w*|геро\w*)|group|different (?:people|characters|individuals))\b", flags);
    }

    private string Identity(int number, CastMember[] cast)
    {
        var image = Pictures[number - 1];
        var card = image.Direction;
        var tag = Subject(number);
        if (card is not { Category: "performer" or "lead" or "support" or "creature", CanDuplicate: false,
                Layout: "single" or "views" or "states", CountInFrame: "" or "1" }) return tag + " in view";
        var member = cast.FirstOrDefault(c => c.Images.Contains(number));
        var name = member is { Alias.Length: > 0 } ? " (" + member.Alias + ")" : "";
        var type = card.Category == "creature" ? "creature" : "person";
        var sheet = card.Layout != "single" || MultipleViews(card.Reading?.Visible ?? "")
            || member is not null && MultipleViews(Materials.Cards[member.Card - 1].Description);
        return $"{tag}{name} appears exactly once as one {type}" +
            (sheet ? ". " + SheetCue : "") +
            ". Retain the reference proportions, materials and outfit except for the changes shown here";
    }

    // For a controlled replay on a detached copy of a pre-fix score. Keep the original cut
    // times, including notes spanning multiple shots, and never write back a launch ticket.
    internal void Recast(LightProduction state)
    {
        var board = state.Board ?? throw Mismatch();
        var cast = Members(state);
        var beats = state.Beats.ToArray();
        for (var i = 0; i < beats.Length; i++)
            beats[i] = beats[i] with { Photos = ResolvePictures(cast, beats[i], [], [], i == 0 ? null : beats[i - 1], replay: true) };
        var first = 0;
        void Merge(int end)
        {
            var photos = beats[first..end].SelectMany(b => b.Photos).Distinct().Order().ToArray();
            if (photos.Length > SongClipReferences.MaximumCount) throw Invalid();
            for (int i = first; i < end; i++) beats[i] = beats[i] with { Photos = photos };
            first = end;
        }
        var cuts = board.Analysis.Slots.Select(s => SongClipDirectionBoard.Snap(s.StartSeconds)).ToHashSet();
        for (int i = 1; i < beats.Length; i++)
            if (cuts.Contains(board.Entries[i].StartFrame)) Merge(i);
        Merge(beats.Length);
        state.Beats = beats;
    }
}
