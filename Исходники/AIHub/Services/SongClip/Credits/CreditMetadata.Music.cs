using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial record CreditMetadata
{
    // MusicSongMetadata.Create is the source of truth. Conversion, artwork, stem splitting
    // and PCM repair can all set an encoder tag without generating the song.
    private static void AppendMusicCredits(Dictionary<string, string> tags, List<string> song, Func<string, string> label)
    {
        string Tag(string name) => tags.GetValueOrDefault("LOPATA_" + name)?.Trim() ?? "";
        static string Property(JsonElement obj, string name) =>
            obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var item) &&
            item.ValueKind == JsonValueKind.String ? item.GetString() ?? "" : "";
        JsonElement Object(string name)
        {
            var json = Tag(name);
            if (json.Length is 0 or > 131072) return default;
            try { using var doc = JsonDocument.Parse(json); return doc.RootElement.Clone(); }
            catch (JsonException) { return default; }
        }
        static bool Show(string text) => text.Length is > 0 and <= 240 && text != "unknown" &&
            Public(text) && !text.Any(char.IsControl);
        static string ModelName(string variation)
        {
            var id = MusicModelVariants.Normalize(variation);
            return MusicModelVariants.Supported(id) ? MusicModelVariants.Name(id) : "";
        }
        void Add(string name, params string[] lines)
        {
            var valid = lines.Where(Show).Distinct().ToArray();
            if (valid.Length > 0) song.Add(label(name) + "\n" + string.Join('\n', valid));
        }

        string operation = Tag("OPERATION");
        var mode = Property(Object("AUDIO_OPERATION"), "operation");
        var ftw = Object("FTW_RENDER");
        string variation = Tag("VARIATION");
        if (variation == "") variation = Property(ftw, "variation");
        string model = Tag("MODEL");
        if (!Show(model)) model = ModelName(variation);
        bool hasGeneration = Show(model) && (Tag("JOB").Length > 0 || variation.Length > 0 ||
            operation.StartsWith("music.generate", StringComparison.OrdinalIgnoreCase) || operation is "music/generate" or "music.hybrid");
        if (mode == "Restore" || Tag("ADAPTER").Contains("no music generation model", StringComparison.OrdinalIgnoreCase)) return;
        if (!hasGeneration) return;

        string heading = (mode, operation) switch
        {
            ("Cover", _) or (_, "music.flash.cover") => "SongCover",
            ("ReplaceVoice", _) or (_, "music.resing") => "SongVoice",
            ("ReplaceMusic" or "Repaint", _) or (_, "music.flash.continue") => "SongEdit",
            _ => "SongMade"
        };
        Add(heading, "LOPATA");
        var revision = Tag("MODEL_REVISION");
        var precision = Tag("PRECISION").Replace(";", " · ").Replace("=", " ");
        Add("MusicModel", model, Regex.IsMatch(revision, @"^v?\d+(\.\d+)+([+-][\w.]+)?$") ? revision : "", precision);
        var roles = Object("HYBRID_ROLES");
        foreach (var (key, name) in new[] { ("composition", "Composition"), ("performance", "Performance"),
            ("style", "Style"), ("sound", "Sound") })
        {
            if (roles.ValueKind == JsonValueKind.Object && roles.TryGetProperty(key, out var role))
                Add(name, ModelName(Property(role, "model")));
        }
        var loras = Object("LORAS");
        if (loras.ValueKind == JsonValueKind.Array)
        {
            foreach (var lora in loras.EnumerateArray())
            {
                string name = Property(lora, "Name");
                if (name == "") name = Property(lora, "Repository");
                if (Show(name)) Add("Lora", name);
            }
        }
        Add("Separator", Tag("SEPARATOR"));
        if (Tag("COVER_SOURCE") == "generated") Add("Artwork", Tag("COVER_MODEL"));
        string version = Tag("VERSION"), engine = Tag("ENGINE_SET");
        Add("MusicTools", Regex.IsMatch(version, @"^\d+(\.\d+)+[-.\w]*$") ? "LOPATA " + version : "",
            Regex.IsMatch(engine, @"^\d+$") ? label("Engine") + " " + engine : "");
        if (double.TryParse(Tag("GENERATION_SECONDS"), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            && seconds > 0 && seconds < 8640000)
            Add("GenerationTime", string.Format(label("Seconds"), seconds));
    }
}
