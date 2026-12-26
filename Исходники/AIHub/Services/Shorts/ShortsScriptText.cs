using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Services.Shorts;

internal enum ShortsTiming { Legacy, Automatic, Fixed }

internal sealed record ShortsScriptRequest(string Prompt, string[] Roles, ShortsTiming Timing, bool LongPass);

internal sealed record ShortsLiteral(string Text, string Speaker = "", string Language = "")
{
    internal string Dialogue(string speaker, string words)
    {
        var language = Language.Length > 0 ? Language : Regex.IsMatch(Text, "[А-Яа-яЁё]") ? "Russian" : "English";
        return $"({speaker}) <d>[{language}] {words}</d>";
    }

    // Reading-time estimate only. A speaker's delivery is independent of camera speed.
    internal double ReadingSeconds(double rate)
    {
        var words = Regex.Matches(Text, @"[\p{L}\d]+").Count;
        var vowels = Regex.Matches(Text, "[аеёиоуыэюя]", RegexOptions.IgnoreCase).Count;
        var pauses = Regex.Matches(Text.TrimEnd('.', '?', '!'), @"[.!?…]+").Count;
        var normal = Math.Round(Math.Max(.6, Math.Max(words / 2.8, vowels / 5.5) + pauses * .18), 1);
        return Math.Round(normal / rate, 2);
    }
}

// Capture literals before the model sees the direction. Each occurrence, even a verbatim repeat,
// has a separate key. Neither the model nor the component translating prose writes the actual words.
internal sealed partial record ShortsScriptText(string Description, string[] Roles, Dictionary<string, ShortsLiteral> Fragments)
{
    internal static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    [GeneratedRegex("""(?<tag>(?:\((?<speaker>S[1-9]\d*)\)\s*)?<d>\s*(?:\[(?<language>[^\[\]<>\r\n]+)\]\s*)?(?<words>[^<>]+)</d>)|(?<actor>\(S[1-9]\d*(?:,\s*S[1-9]\d*)*\))|\((?<print>[^()]+)\)|«(?<q>[^»]+)»|“(?<q>[^”]+)”|„(?<q>[^“”]+)[“”]|"(?<q>[^"]+)"|(?<invalid>[()«»“”„"]|</?d>)""",
        RegexOptions.CultureInvariant, 250)]
    private static partial Regex Markers();

    internal static ShortsScriptText Parse(ShortsScriptRequest source)
    {
        var fragments = new Dictionary<string, ShortsLiteral>();
        var description = Markers().Replace(source.Prompt, m =>
        {
            if (m.Groups["actor"].Success) return m.Value;
            bool explicitLine = m.Groups["tag"].Success, print = m.Groups["print"].Success;
            var text = m.Groups[explicitLine ? "words" : print ? "print" : "q"].Value;
            if (m.Groups["invalid"].Success || string.IsNullOrWhiteSpace(text) ||
                text.Contains("<d>", StringComparison.OrdinalIgnoreCase) || text.Contains("</d>", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Shorts.ScriptMarks");
            var id = (explicitLine ? "L" : print ? "T" : "Q") + (fragments.Count + 1);
            fragments.Add(id, new(text, m.Groups["speaker"].Value, m.Groups["language"].Value));
            return explicitLine ? "{" + id + "}" : m.Value[..1] + id + m.Value[^1..];
        });
        return new(description, source.Roles, fragments);
    }

    internal string Input() => JsonSerializer.Serialize(new
    {
        description = Description, roles = Roles,
        fragments = Fragments.ToDictionary(p => p.Key, p => p.Key.StartsWith('T')
            ? (object)new { text = p.Value.Text } : new { text = p.Value.Text, speaker = p.Value.Speaker })
    }, Json);

    internal object ResponseSchema()
    {
        string[] Keys(bool printed) => Fragments.Keys.Where(k => k.StartsWith('T') == printed).Prepend("").ToArray();
        var text = new { type = "string" };
        var number = new { type = "number" };
        var props = new
        {
            action = text, sound = text, lineId = new { type = "string", @enum = Keys(false) }, speaker = text,
            rate = number, textId = new { type = "string", @enum = Keys(true) }, surface = text, motionSeconds = number
        };
        var fields = new Dictionary<string, object>();
        if (Roles.Length > 0)
            fields.Add("roles", new { type = "array", items = text, minItems = Roles.Length, maxItems = Roles.Length });
        fields.Add("intervals", new { type = "array", items = new
        {
            type = "object", additionalProperties = false, properties = props,
            required = new[] { "action", "sound", "lineId", "speaker", "rate", "textId", "surface", "motionSeconds" }
        } });
        return new { type = "json_schema", json_schema = new
        {
            name = "shorts_scene_clock", strict = true, schema = new
            {
                type = "object", additionalProperties = false, required = fields.Keys.ToArray(), properties = fields
            }
        } };
    }
}
