using System.IO;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace AIHub.Services.SongClip;

// Value-only records: a reloaded attempt must compare equal to its immutable snapshot.
internal sealed record SongClipDirectionCard
{
    public string EntityId { get; init; } = "";
    public string Category { get; init; } = "performer";
    public string Layout { get; init; } = "single";
    public string Fidelity { get; init; } = "recognizable";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipDirectionTraits? Traits { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GroupPart { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipCastReview? CastReview { get; init; }
    public string Role { get; init; } = "none";
    public string Gender { get; init; } = "unspecified";
    public int? Views { get; init; }
    public int? Subjects { get; init; }
    public string Name { get; init; } = "";
    public string Age { get; init; } = "";
    public string CountInFrame { get; init; } = "";
    public string Appearances { get; init; } = "";
    public string Rules { get; init; } = "";
    public string Notes { get; init; } = "";
    public bool Lead { get; init; }
    public bool CanSing { get; init; }
    public bool CanSpeak { get; init; }
    public bool CanPlay { get; init; }
    public bool CanDance { get; init; }
    public bool CanDuplicate { get; init; }
    public SongClipDirectionReading? Reading { get; init; }
}

internal sealed record SongClipDirectionReading(string SourceHash, string InputKey, string Visible,
    string Details, string Possible, string Unknown, OutputModelUse Model, OutputModelUse Projector, DateTimeOffset CreatedUtc);

internal static partial class SongClipDirectionReference
{
    internal static readonly string[] Categories = ["performer", "lead", "support", "crowd", "creature", "object", "world", "appearance", "style", "staging"];
    internal static readonly string[] Layouts = ["single", "views", "states", "group", "kit", "options"];
    internal static readonly string[] Fidelities = ["strict", "recognizable", "basis", "example"];
    internal static readonly string[] Genders = ["unspecified", "female", "male", "other"];
    internal static readonly string[] Roles = ["none", "leadVocal", "backing", "secondVoice", "instrument", "dance", "band"];
    internal static bool Participant(string category) => category is "performer" or "lead" or "support" or "crowd" or "creature";
    internal static bool One(string layout) => layout is "single" or "views" or "states";
    internal static int MinViews(string layout) => layout is "views" or "states" ? 2 : 1;
    internal static int MinSubjects(string layout) => layout is "group" or "kit" ? 2 : 1;
    internal static bool Vocal(string role) => role is "leadVocal" or "backing" or "secondVoice";

    // The three transport channels stay byte-compatible with the native H3 reader.
    // In particular a silent supporting character can appear alone in a cutaway.
    internal static string Kind(SongClipDirectionCard card) => card.Category switch
    {
        "world" or "style" or "staging" => "world",
        "performer" => "performer",
        _ when Participant(card.Category) && (card.CanSing || card.Role != "none") => "performer",
        _ => "object"
    };

    internal static SongClipReference Create(string file, string description, SongClipDirectionCard card)
    {
        if (string.IsNullOrWhiteSpace(description)) throw new InvalidDataException(SongClipReferences.Invalid);
        if (string.IsNullOrEmpty(card.EntityId)) card = card with { EntityId = Guid.NewGuid().ToString("N") };
        if (One(card.Layout) && card.Subjects is null) card = card with { Subjects = 1 };
        if (card.Layout == "single" && card.Views is null) card = card with { Views = 1 };
        if (card.Category == "lead") card = card with { Lead = true };
        if (Vocal(card.Role)) card = card with { CanSing = true };
        if (card.Role == "instrument") card = card with { CanPlay = true };
        if (card.Role == "dance") card = card with { CanDance = true };
        var result = new SongClipReference(file, Kind(card), description.Trim()) { Direction = card };
        Validate(result);
        return result;
    }

    internal static void Validate(SongClipReference reference)
    {
        var card = reference.Direction;
        if (card is null || !Guid.TryParseExact(card.EntityId, "N", out _) || !Categories.Contains(card.Category)
            || !Layouts.Contains(card.Layout) || !Fidelities.Contains(card.Fidelity)
            || !Genders.Contains(card.Gender) || !Roles.Contains(card.Role) || Kind(card) != reference.Kind
            || card.Subjects < MinSubjects(card.Layout) || card.Views < MinViews(card.Layout)
            || (One(card.Layout) && card.Subjects != 1) || (card.Layout == "single" && card.Views != 1)
            || (card.GroupPart is { } part && (card.Layout != "group" || part == "all" || !SongClipDirectionTraits.GroupParts.Contains(part)))
            || (card.CastReview is { } review && !SongClipCast.Valid(review))
            || (card.Traits is not null && card.Traits.Values.Keys.Except(SongClipDirectionTraits.For(card.Category)).Any())
            || (card.Layout == "group" && card.GroupPart is null && card.Gender != "unspecified")
            || (Vocal(card.Role) && !card.CanSing)
            || (!Participant(card.Category) && (card.CanSing || card.CanDance || card.CanPlay || card.CanSpeak
                || card.Role != "none" || card.Gender != "unspecified" || card.Lead || card.CanDuplicate))
            || new[] {card.Name, card.Age, card.CountInFrame, card.Appearances, card.Rules, card.Notes}.Any(InvalidText))
            throw new InvalidDataException(SongClipReferences.Invalid);
    }

    private static bool InvalidText(string? value) => value is null || value.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t'));

    private static string Hash(object data) =>
        Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(data)));

    internal static string InputKey(SongClipReference reference, string hash)
    {
        var card = reference.Direction!;
        var key = Hash(new { version = 1, hash, reference.Description, card.EntityId, card.Category, card.Layout,
            card.Role, card.Gender, card.Views, card.Subjects, card.Name, card.Age, card.Lead, card.CanSing,
            card.CanSpeak, card.CanPlay, card.CanDance, card.CanDuplicate });
        return card.GroupPart is null ? key : Hash(new { key, card.GroupPart });
    }

    internal static SongClipDirectionReading? Active(SongClipReference reference, string? hash = null)
    {
        if (reference.Direction?.Reading is not { } reading || reading.SourceHash is not { Length: 64 }
            || hash is not null && hash != reading.SourceHash || reading.InputKey != InputKey(reference, reading.SourceHash)
            || string.IsNullOrWhiteSpace(reading.Visible) || new[] { reading.Visible, reading.Details, reading.Possible, reading.Unknown }.Any(InvalidText)
            || reading.Model != VisionModel || reading.Projector != VisionProjector) return null;
        return reading;
    }

    internal static OutputModelUse[] Models(SongClipAttempt attempt) => !attempt.NewDirection ? []
        : SongClipReferences.For(attempt).Select(r => Active(r)).OfType<SongClipDirectionReading>()
            .SelectMany(reading => new[] { reading.Model, reading.Projector }).Distinct().ToArray();

    private static readonly JsonSerializerOptions TextOptions = new()
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull
    };

    internal static string Context(SongClipAttempt attempt)
    {
        if (!attempt.NewDirection) return "";
        var references = SongClipReferences.For(attempt);
        if (references.Length == 0) return "";
        return JsonSerializer.Serialize(references.Select((r, i) => Payload(r, i + 1,
            Array.FindIndex(references, other => other.Direction?.EntityId == r.Direction?.EntityId) + 1, references)), TextOptions);
    }

    internal static object Payload(SongClipReference r, int index, int identity, SongClipReference[]? pictures = null)
    {
        Validate(r);
        var c = r.Direction!;
        var observation = Active(r);
        var actor = Participant(c.Category);
        var paired = c.GroupPart is not null && pictures is not null && c.CastReview?.PortraitEntity is { } peer
            ? 1 + Array.FindIndex(pictures, p => p.Direction?.EntityId == peer) : 0;
        var role = paired == 0 ? r.Description :
            $"Use only the {c.GroupPart} person. The {c.CastReview!.PortraitPart} person is represented by picture {paired}. " +
            $"Select both pictures for a pair, one for a solo. Never duplicate the other person. Original group description: {r.Description}";
        return new
        {
            index, sameEntityAsPicture = index == identity ? (int?)null : identity, category = c.Category,
            name = Empty(c.Name), userRole = role, mainCharacter = c.Lead ? true : (bool?)null,
            performance = c.Role == "none" ? null : c.Role, gender = c.Gender == "unspecified" ? null : c.Gender, age = Empty(c.Age),
            layout = c.Layout, views = c.Views, uniqueSubjects = c.Subjects, countInShot = Empty(c.CountInFrame), appearances = Empty(c.Appearances),
            permissions = actor ? new { sing = c.CanSing, speak = c.CanSpeak, playInstrument = c.CanPlay, dance = c.CanDance, copies = c.CanDuplicate } : null,
            groupSelectionOnly = c.GroupPart, fidelity = c.Fidelity, overrides = c.Traits?.Values,
            keepOrChange = Empty(c.Rules), userCorrections = Empty(c.Notes),
            initialOnly = observation is null ? null : new { observed = observation.Visible, details = observation.Details,
                possibleOnly = observation.Possible, unknown = observation.Unknown }
        };
    }

    private static string? Empty(string value) => string.IsNullOrWhiteSpace(value) ? null : value;

    // Both positions must have been confirmed. A foreground/background pair, an
    // ambiguous photo or a sheet of views cannot be divided down the middle.
    internal static string? PortraitHalf(SongClipDirectionCard? card) =>
        card is { Layout: "group", Subjects: 2, CastReview.PortraitEntity: not null }
        && (card.GroupPart, card.CastReview.PortraitPart) is ("left", "right") or ("right", "left")
            ? card.GroupPart : null;

    internal static string H3(SongClipAttempt attempt, SongClipMontageShot shot,
        IReadOnlyDictionary<int, string[]>? changedTraits = null)
    {
        if (!attempt.NewDirection || shot.ReferenceIndices.Length == 0) return "";
        var references = SongClipReferences.For(attempt);
        var hints = new List<string>();
        var portrayals = SongClipSubjectVariants.Portrayals(shot.Prompt);
        var seen = new Dictionary<string, int>();
        foreach (var index in shot.ReferenceIndices)
        {
            if (index < 1 || index > references.Length) throw new InvalidDataException(SongClipReferences.Invalid);
            if (references[index - 1].Direction is not { } card) continue;
            var derivedOnly = portrayals.Any(x => x.Source == index && !x.IncludesOriginal);
            if (derivedOnly) continue;
            var tag = $"<Subject {index}>";
            if (seen.TryGetValue(card.EntityId, out var first))
            {
                hints.Add($"{tag} is another view of <Subject {first}>, not an additional subject.");
                continue;
            }
            seen.Add(card.EntityId, index);
            var what = card.Category switch {
                "appearance" => "specified appearance details only, omit the source person's identity, pose and background",
                "style" => "visual treatment only, omit depicted subjects",
                "staging" => "composition, pose and angle only, omit source identities",
                "world" => "setting", "object" => "prop", "creature" => "creature", "crowd" => "diverse extras",
                "lead" => "main character", "support" => "supporting character", _ => "performer"
            };
            var how = card.Fidelity switch {
                "strict" => "retain required details precisely", "recognizable" => "keep distinctive features recognizable",
                "basis" => "adapt the design to this scene", _ => "take inspiration only"
            };
            var extra = card.Layout switch {
                "group" when changedTraits is not null && !attempt.LightPro && PortraitHalf(card) is not null =>
                    " Use this cropped portrait only for the character's identity. Keep the shot's setting throughout. Ignore the photo background.",
                "views" or "states" => " One identity across all views. Use one view or state, no sheet layout.",
                "options" => " Use one alternative.", "kit" => " Keep the set coherent.",
                "group" when card.GroupPart is not null => $" Use only the subject at the {card.GroupPart} of this group photo.",
                "group" when card.Subjects is int n => $" Group reference of {n} distinct subjects.", _ => ""
            };
            if (int.TryParse(card.CountInFrame, out var count) && count > 0) extra += $" Count on screen: {count}.";
            if (card.GroupPart is not null && card.CastReview is { PortraitEntity: { } peer, PortraitPart: { } other })
            {
                var associated = shot.ReferenceIndices.FirstOrDefault(n => n > 0 && n <= references.Length &&
                    references[n - 1].Direction?.EntityId == peer && !portrayals.Any(p => p.Source == n && !p.IncludesOriginal));
                var cropped = changedTraits is not null && !attempt.LightPro && PortraitHalf(card) is not null;
                extra += associated == 0
                    ? cropped ? " Keep only this participant." : $" Exclude the {other} person in this photo."
                    : cropped ? $" The other participant is represented by <Subject {associated}>. Depict that person only once."
                        : $" The {other} person in this photo is already represented by <Subject {associated}>. Depict that person only once.";
            }
            var traits = card.Traits;
            if (traits is not null && changedTraits is not null && changedTraits.TryGetValue(index, out var changed))
                traits = SongClipDirectionTraits.From(traits.Values.Where(pair =>
                    pair.Value is "ignore" or "free" || !changed.Contains(pair.Key)).ToDictionary());
            if (traits is not null) extra += " " + traits.H3();
            if (card.Gender is "male" or "female") what = card.Gender + " " + what;
            if (Participant(card.Category) && !card.CanSing) extra += card.CanSpeak ? " No singing." : " No speech or singing.";
            if (Participant(card.Category) && !card.CanDuplicate)
                extra += changedTraits is null ? " No cloned faces." : " No duplicates.";
            if (changedTraits is not null) how += " only where visible and unchanged in the directed shot";
            hints.Add($"{tag}: {what}, {how}.{extra}");
        }
        return string.Join(" ", hints);
    }
}
