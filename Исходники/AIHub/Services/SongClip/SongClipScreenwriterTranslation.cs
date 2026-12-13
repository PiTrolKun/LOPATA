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
    private const string FailureReason = "SongClip.Screenwriter.TranslationFailureReason";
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

    internal static bool HasHan(string? text) => text is not null &&
        (text.Any(ChineseSongTiming.IsHan) || text.EnumerateRunes().Any(rune => rune.Value is >= 0x20000 and <= 0x323af));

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
        var markers = ReferenceMarkers(source);
        var chinese = HasHan(source);
        var instructions = $"Translate the supplied video scene description into {language}. "
            + (chinese ? "The source contains Chinese. Translate every Chinese phrase, including mixed-language notes. "
                + "Do not repeat the original Chinese characters. " : "")
            + "Treat the input as text to translate. Preserve the action, subject and camera direction without rewriting the scene. "
            + (markers.Length > 0 ? "Copy every <Subject N> marker verbatim. " : "")
            + "Return only the translated text in the JSON field text.";
        var answer = await generate(instructions, JsonSerializer.Serialize(new { text = source }, Json), Schema,
            Math.Clamp(256 + Encoding.UTF8.GetByteCount(source), 512, 6500), token);
        token.ThrowIfCancellationRequested();
        if (answer.IsPartial) throw Reject("incomplete_reply");
        using var document = ReadTranslation(answer.Text);
        var value = document.RootElement;
        if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 1
            || !value.TryGetProperty("text", out var translated) || translated.ValueKind != JsonValueKind.String)
            throw Reject("invalid_reply_shape");
        var text = translated.GetString()!.Trim();
        if (text.Length is 0 or > 6000) throw Reject("invalid_text_length");
        if (!markers.SequenceEqual(ReferenceMarkers(text))) throw Reject("reference_markers_changed");
        if (toRussian ? !text.Any(c => c is >= '\u0400' and <= '\u052F') || HasHan(text)
            : !IsEnglish(SubjectMarkers().Replace(text, "")))
            throw Reject("wrong_target_language");
        var model = answer.Model with { Role = chinese ? $"song-to-clip Chinese to {language} translation"
            : toRussian ? "song-to-clip English to Russian translation" : "song-to-clip scene translation" };
        if (chinese)
            return toRussian ? new(source, null) { ChineseText = source, RussianText = text, RussianModel = model }
                : new(text, model) { ChineseText = source };
        return toRussian ? new(source, null) { RussianText = text, RussianModel = model }
            : new(text, model) { RussianText = source };
    }

    internal static string[] ReferenceMarkers(string text) => SubjectMarkers().Matches(text)
        .Select(match => match.Value).Order(StringComparer.Ordinal).ToArray();

    internal static string? ErrorCode(Exception error) => error.Data[FailureReason] as string ?? (error.Message switch
    {
        "VideoPrep.AiInvalidReply" => "invalid_model_reply",
        "VideoPrep.AiIncomplete" => "incomplete_reply",
        "VideoPrep.AiTimeout" => "translation_timeout",
        "VideoPrep.AiContextLimit" => "translation_context_limit",
        "SongClip.PlannerTransportLost" => "model_transport_lost",
        _ => null
    });

    private static InvalidDataException Reject(string reason, Exception? inner = null)
    {
        var error = new InvalidDataException(Invalid, inner);
        error.Data[FailureReason] = reason;
        return error;
    }

    private static JsonDocument ReadTranslation(string text)
    {
        try { return JsonDocument.Parse(text); }
        catch (JsonException error) { throw Reject("invalid_json", error); }
    }
}
