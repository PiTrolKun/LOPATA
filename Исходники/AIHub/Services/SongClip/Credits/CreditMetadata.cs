using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using AIHub.Services.VideoEditor;

namespace AIHub.Services.SongClip;

internal sealed partial record CreditMetadata(CreditText Text, Dictionary<string, string> Extra)
{
    internal static async Task RememberExternalSongAsync(SongClipProject project, string original,
        Func<string, string> localize, CancellationToken token)
    {
        // Use the source even when the audio preparation step returned a cached WAV.
        // Never keep a second audio file, the original path, or the private metadata.
        try
        {
            var text = (await ReadAsync(original, null, new(), localize, token)).Text;
            static string? Section(string value) => value.Length is > 0 and <= 32000 ? value : null;
            var artists = Section(text.Artists);
            var song = Section(text.Song);
            if (artists != null || song != null)
                project.Credits = (project.Credits ?? new()) with { ImportedArtists = artists, ImportedSong = song };
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or VideoGenerationWorkerCrashException or NotSupportedException)
        {
            // The prepared file is still usable and its own tags remain available.
            OwnedProcessRegistry.Log("song_clip_original_credits_unavailable", "SongClip", detail: e.GetType().Name);
        }
    }

    internal static async Task<CreditMetadata> ReadAsync(string? song, string? video, CreditDetails detail,
        Func<string, string> localize, CancellationToken token, Dictionary<string, string>? videoTags = null,
        double? videoGenerationSeconds = null, SongClipRunMode? runMode = null, bool planned = false)
    {
        if (File.Exists(song) || videoTags == null && File.Exists(video)) await VideoRuntime.PrepareAsync(token);
        var tags = await Probe(song);
        // WAV can store our generation tags in an embedded ID3 chunk absent from ffprobe's INFO view.
        if (File.Exists(song))
        {
            try
            {
                await Task.Run(() => AudioConversionMetadata.ReadTagBlocks(AudioMetadataArchive.Read(song), tags, []), token);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or ArgumentException or FormatException or OverflowException)
            {
                OwnedProcessRegistry.Log("song_clip_credit_native_tags_unavailable", "SongClip");
            }
        }
        videoTags ??= await Probe(video);
        return Create(tags, videoTags.GetValueOrDefault("LOPATA_VIDEO"), detail.Passport, localize, videoGenerationSeconds,
            runMode, planned, video != null);

        async Task<Dictionary<string, string>> Probe(string? path)
        {
            if (File.Exists(path))
            {
                try
                {
                    using var data = await VideoRuntime.ProbeAsync(path, token);
                    return AudioConversionMetadata.ProbeTags(data.RootElement);
                }
                catch (Exception e) when (e is IOException or JsonException or VideoGenerationWorkerCrashException)
                {
                    OwnedProcessRegistry.Log("song_clip_credit_tags_unavailable", "SongClip");
                }
            }
            return new(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static readonly Dictionary<string, string> Fields = new()
    {
        ["artist"] = "Artists",
        ["artists"] = "Artists",
        ["performer"] = "Artists",
        ["performers"] = "Artists",
        ["albumartist"] = "AlbumArtist",
        ["band"] = "Group",
        ["featuredartist"] = "Guests",
        ["featuring"] = "Guests",
        ["musicians"] = "Musicians",
        ["vocals"] = "Vocal",
        ["vocal"] = "Vocal",
        ["singer"] = "Vocal",
        ["conductor"] = "Conductor",
        ["title"] = "Song",
        ["album"] = "Album",
        ["date"] = "Year",
        ["year"] = "Year",
        ["track"] = "Track",
        ["tracknumber"] = "Track",
        ["genre"] = "Genre",
        ["disc"] = "Disc",
        ["composer"] = "Composer",
        ["lyricist"] = "Lyricist",
        ["writer"] = "Writer",
        ["author"] = "Writer",
        ["publisher"] = "Publisher",
        ["label"] = "Publisher",
        ["producer"] = "Producer",
        ["arranger"] = "Arranger",
        ["copyright"] = "Rights"
    };

    internal static CreditMetadata Create(Dictionary<string, string> tags, string? json, string? computer,
        Func<string, string> localize, double? videoGenerationSeconds = null,
        SongClipRunMode? runMode = null, bool planned = false, bool hasResult = false)
    {
        string L(string key) => localize("SongClip.Credits." + key);
        tags = new Dictionary<string, string>(tags, StringComparer.OrdinalIgnoreCase);
        var artists = new List<string>();
        var song = new List<string>();
        var extra = new Dictionary<string, string>();
        var names = new HashSet<(string, string)>();
        var info = new Dictionary<string, List<string>>();
        foreach (var (key, original) in tags)
        {
            var id = Regex.Replace(key.ToLowerInvariant(), @"[ _-]", "");
            if (string.IsNullOrWhiteSpace(original) || original.Length > 32000 ||
                Regex.IsMatch(id, "lyrics|lrc|sync|timestamp|encodedby|encoder|filename|password|token|command|location|path|^lopata|^itunes|^handlername|^vendorid|^language|^majorbrand|^minorversion|^compatiblebrands") ||
                !Public(original)) continue;
            var value = original.Trim();
            if (id == "producer" && value.StartsWith("LOPATA ", StringComparison.OrdinalIgnoreCase) && value.Contains("engine set")) continue;
            if (id == "date" && Regex.IsMatch(value, @"^\d{4}-\d\d-\d\dT")) value = value[..4];
            bool performer = id.StartsWith("performer:") || id.StartsWith("musician:") ||
                id is "guitar" or "bass" or "drums" or "piano" or "violin" or "backingvocals";
            if (!Fields.TryGetValue(id, out string? field) && !performer || value.Length > 500 && field != "Artists")
            {
                if (Public(key)) extra[key] = value;
                continue;
            }
            if (performer || field is "Artists" or "AlbumArtist" or "Group" or "Guests" or "Musicians" or "Vocal" or "Conductor")
            {
                string role = performer ? key[(key.IndexOf(':') + 1)..].Trim() : L(field!);
                var people = Regex.Split(value, @"[;\r\n]+|(?<!\bAC)/(?!=|/)", RegexOptions.IgnoreCase)
                    .Select(v => v.Trim()).Where(v => v.Length > 0 && names.Add((role, v))).ToList();
                if (field == "Artists" && people.Count > 0)
                {
                    var group = Regex.Match(people[0], @"^(.+?\b(?:группа|band|ensemble|оркестр)|группа|band)\s+(.+)$", RegexOptions.IgnoreCase);
                    if (group.Success)
                    {
                        artists.Add(group.Groups[1].Value + "\n" + group.Groups[2].Value);
                        people.RemoveAt(0);
                    }
                }
                while (people.Count > 0)
                {
                    int size = people.Count == 5 || people.Count == 4 ? 2 : Math.Min(3, people.Count);
                    artists.Add(role + "\n" + string.Join('\n', people.Take(size)));
                    people.RemoveRange(0, size);
                }
            }
            else if (field != null)
            {
                if (!info.TryGetValue(field, out var values)) info[field] = values = [];
                if (!values.Contains(value)) values.Add(value);
            }
        }

        string Take(string field) => info.Remove(field, out var values) ? string.Join(" · ", values) : "";
        var title = Take("Song");
        if (title.Length > 0)
        {
            var track = Take("Track");
            string details = string.Join("    /    ", new[] { Take("Year"), track.Length > 0 ? L("Track") + " " + track : "", Take("Genre") }
                .Where(s => s.Length > 0));
            song.Add(string.Join('\n', new[] { L("Song"), title, Take("Album"), details }.Where(s => s.Length > 0)));
        }
        foreach (var (field, values) in info) song.Add(L(field) + "\n" + string.Join('\n', values));
        AppendMusicCredits(tags, song, L);
        if (tags.TryGetValue("LOPATA_STYLE", out string? style) && style.Length is > 0 and <= 2000 && Public(style))
            extra.TryAdd(L("Style"), style);
        var video = Video(json, L, videoGenerationSeconds, out var saved);
        runMode ??= saved;
        var mode = runMode != null || hasResult
            ? L(planned ? "ModePlanned" : "Mode") + "\n" + SongClipRunMode.Label(runMode, localize) : null;
        var text = new CreditText(string.Join("\n\n", artists), string.Join("\n\n", song), video, computer ?? "")
            { ModeCard = mode, RequiredMode = runMode?.Preparation == "lightPRO" };
        return new(text.WithMode(video), extra);
    }

    private static bool Public(string text) => !Regex.IsMatch(text,
        @"(?:[a-zA-Z]:[\\/]|\\|://|(?:^|\s)/(?:[^/\s]+/)|\b[0-9A-Fa-f]{24,}\b|--\w+\s|^\s*[\{\[])");

    private static string Video(string? json, Func<string, string> label, double? generationSeconds, out SongClipRunMode? mode)
    {
        var groups = new List<string> { label("Assembled") + "\nLOPATA" };
        OutputProvenance? data = null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try { data = JsonSerializer.Deserialize<OutputProvenance>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }); }
            catch (JsonException) { } // A result can still have a valid duration in generation history.
        }
        mode = SongClipRunMode.From(data);
        var models = new Dictionary<string, List<string>>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in data?.Models ?? [])
        {
            if (entry == null || string.IsNullOrWhiteSpace(entry.Name) || !Public(entry.Name)) continue;
            string role = entry.Role switch
            {
                "song-to-clip story" => label("Script"),
                "song-to-clip semantic planning" => label("Plan"),
                "reference analysis" or "vision projector" => label("References"),
                "video and audio diffusion" => label("Diffusion"),
                "text and image encoder" => label("Encoder"),
                "video decoder" or "audio encoder and decoder" => label("Decode"),
                "music-context continuation" or "beat analysis and montage routing" => label("Motion"),
                "runtime" or "accelerated H3 runtime" => label("Runtime"),
                "progressive H3 latent upscaling" => label("Upscale"),
                "RTX denoising and output finishing" => label("Finish"),
                "ULTRA LOPATA RV91 final pass" => label("FinalPass"),
                "ULTRA LOPATA RV91 first pass" => label("FirstPass"),
                "ULTRA LOPATA RV91 scene restoration" => label("Restoration"),
                { Length: > 0 } text when Public(text) => text,
                _ => label("Technology")
            };
            var model = Regex.Replace(entry.Name, @"\.(safetensors|gguf|onnx)$", "", RegexOptions.IgnoreCase);
            if (model != entry.Name)
                model = model.Replace('_', ' ').Replace("minimax h3", "MiniMax H3").Replace("ref2va", "Ref2VA")
                    .Replace("convrot", "ConvRot").Replace("int8", "INT8").Replace("fp32", "FP32")
                    .Replace("vae", "VAE").Replace("qwen3vl", "Qwen3-VL").Replace("32b", "32B");
            if (entry.Id is "video-h3-source-upscaler" or "video-h3-upscale-model" &&
                model.Contains("Minimax_h3_latent_Upscaler", StringComparison.OrdinalIgnoreCase))
                model = "H3 Latent Upscaler · LBH-123-AI";
            if (entry.Revision is { Length: > 0 and < 40 } revision &&
                Regex.IsMatch(revision, @"^v?\d+(?:\.\d+)+(?:[+-][\w.]+)?$") && !model.Contains(revision))
                model += " · " + revision;
            if (!models.TryGetValue(role, out var list)) models[role] = list = [];
            if (names.Add(role + "\n" + model)) list.Add(model);
        }
        foreach (var (role, list) in models) groups.Add(role + "\n" + string.Join('\n', list));
        if (data?.ModelHistory is { Length: > 0 } history)
        {
            var facts = history.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(v => v is not ("recorded-inference" or "not-applicable" or "source-generation-history-unknown")
                    && Public(v) && !v.Any(char.IsControl) && v.Length <= 500).Distinct().ToList();
            if (facts.Count > 0) groups.Add(label("Technology") + "\n" + string.Join('\n', facts));
        }
        if (!SongClipGenerationTimes.Valid(generationSeconds)) generationSeconds = data?.GenerationSeconds;
        if (generationSeconds is double seconds && SongClipGenerationTimes.Valid(seconds))
            groups.Add(label("VideoGenerationTime") + "\n" + GenerationHistory.FormatDuration(seconds));
        return string.Join("\n\n", groups);
    }
}
