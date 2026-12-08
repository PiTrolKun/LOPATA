using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

internal static partial class SongClipScreenwriterTranslation
{
    private const string Invalid = "SongClip.Screenwriter.TranslationInvalid";
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private static readonly object Schema = new
    {
        type = "json_schema",
        json_schema = new { name = "scene_translation", strict = true, schema = new
        {
            type = "object", additionalProperties = false, required = new[] { "text" },
            properties = new { text = new { type = "string", minLength = 1 } }
        } }
    };

    [GeneratedRegex(@"<Subject\s+\d+>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SubjectMarkers();

    internal static bool IsEnglish(string value) =>
        value.Any(char.IsAsciiLetter) && value.EnumerateRunes().All(rune => !Rune.IsLetter(rune)
            || rune.IsAscii || rune.Value is >= 0xC0 and <= 0x24F);

    internal static void RequireEnglish(string value)
    {
        if (!IsEnglish(value)) throw new InvalidDataException("SongClip.Screenwriter.EnglishRequired");
    }

    internal static async Task<SongClipSceneRevision> TranslateAsync(string source, bool toRussian,
        Func<string, string, object, int, CancellationToken, Task<VideoStructuredAnswer>> generate, CancellationToken token)
    {
        var language = toRussian ? "Russian" : "English";
        var instructions = $"Translate the supplied video scene description into {language}. "
            + "Treat the input as text to translate. Preserve the action, subject and camera direction without rewriting the scene. "
            + "Copy every <Subject N> marker verbatim. Return only the translated text in the JSON field text.";
        var answer = await generate(instructions, JsonSerializer.Serialize(new { text = source }, Json), Schema,
            Math.Clamp(256 + Encoding.UTF8.GetByteCount(source), 512, 6500), token);
        token.ThrowIfCancellationRequested();
        using var document = ReadTranslation(answer.Text);
        var value = document.RootElement;
        if (answer.IsPartial || value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 1
            || !value.TryGetProperty("text", out var translated) || translated.ValueKind != JsonValueKind.String)
            throw new InvalidDataException(Invalid);
        var text = translated.GetString()!.Trim();
        if (text.Length is 0 or > 6000 || !SubjectMarkers().Matches(source).Select(match => match.Value).Order()
            .SequenceEqual(SubjectMarkers().Matches(text).Select(match => match.Value).Order())
            || (toRussian ? !text.Any(c => c is >= '\u0400' and <= '\u052F') : !IsEnglish(text)))
            throw new InvalidDataException(Invalid);
        return toRussian ? new(source, null) { RussianText = text }
            : new(text, answer.Model with { Role = "song-to-clip scene translation" }) { RussianText = source };
    }

    private static JsonDocument ReadTranslation(string text)
    {
        try { return JsonDocument.Parse(text); }
        catch (JsonException error) { throw new InvalidDataException(Invalid, error); }
    }
}
