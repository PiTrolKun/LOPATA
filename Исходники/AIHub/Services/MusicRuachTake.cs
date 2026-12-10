using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>Reads the lyrics only. A third-party take card does not prove a generation recipe belongs to the audio.</summary>
internal static class MusicRuachTake
{
    private const int MaximumCardBytes = 1 << 20;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    internal static string ReadLyrics(string path, JsonElement format)
    {
        if (format.ValueKind != JsonValueKind.Object ||
            !format.TryGetProperty("format_name", out var name) || name.ValueKind != JsonValueKind.String ||
            !format.TryGetProperty("duration", out var duration) || duration.ValueKind != JsonValueKind.String ||
            !double.TryParse(duration.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
            !double.IsFinite(seconds) || seconds is <= 0 or > MusicFtwCatalog.MaximumSeconds + 1)
            return "";
        try
        {
            var raw = name.GetString() switch
            {
                "wav" => ReadWaveCard(path),
                "flac" => ReadFlacCard(format),
                _ => null
            };
            if (string.IsNullOrEmpty(raw) || Utf8.GetByteCount(raw) > MaximumCardBytes) return "";
            using var card = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 16 });
            var root = card.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String ||
                schema.GetString() != "ruach.take-card/1" ||
                !root.TryGetProperty("meta", out var meta) || meta.ValueKind != JsonValueKind.Object ||
                !meta.TryGetProperty("seconds", out var length) || length.ValueKind != JsonValueKind.Number ||
                !length.TryGetDouble(out var recorded) || !double.IsFinite(recorded) ||
                recorded <= 0 || Math.Abs(recorded - seconds) > 0.15 ||
                !root.TryGetProperty("recipe", out var recipe) || recipe.ValueKind != JsonValueKind.Object ||
                !recipe.TryGetProperty("lyrics", out var lyrics) || lyrics.ValueKind != JsonValueKind.String)
                return "";
            var words = MusicTimedLyrics.Normalize(lyrics.GetString() ?? "");
            if (string.IsNullOrWhiteSpace(words)) return "";
            MusicSourceText.Validate(words);
            return words;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or DecoderFallbackException or OverflowException)
        { return ""; }
    }

    private static string? ReadWaveCard(string path)
    {
        var matches = AudioMetadataArchive.Read(path).Where(block => block.Kind == "WAV:rsjs").Take(2).ToArray();
        return matches.Length == 1 && matches[0].Bytes.Length <= MaximumCardBytes
            ? Utf8.GetString(matches[0].Bytes) : null;
    }

    private static string? ReadFlacCard(JsonElement format)
    {
        if (!format.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object) return null;
        var matches = tags.EnumerateObject().Where(tag => tag.Name.Equals("RUACH_TAKE", StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
        return matches.Length == 1 && matches[0].Value.ValueKind == JsonValueKind.String ? matches[0].Value.GetString() : null;
    }
}
