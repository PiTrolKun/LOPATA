using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services;

internal static class MusicFlashRequest
{
    // Flash requires a caption even for lyrics-only requests. Keep defaults out of
    // the editor and project so that an empty genre remains a real user choice.
    internal static string Caption(MusicYueRequest input)
    {
        var style = input.Style.TrimStart('\uFEFF');
        if (!string.IsNullOrWhiteSpace(style)) return style;
        if (input.Wishes is { } wishes)
        {
            var description = MusicWishPrompt.Build(wishes.ToPreferences());
            if (!string.IsNullOrWhiteSpace(description)) return description;
        }
        return string.IsNullOrWhiteSpace(input.Lyrics) ? "Instrumental music" : "A song with vocals matching the lyrics";
    }

    internal static async Task<JsonObject> CreateAsync(MusicYueRequest input, bool scoreOnly, CancellationToken token)
    {
        input.Validate();
        var e = input.EffectiveExpert;
        if (!MusicFlashCatalog.IsFlash(e.Variation) || input.Loras.Length != 0)
            throw new InvalidDataException("Unsupported ACE Music operation.");
        var sample = input.AudioTask is { Enabled: true, Mode: MusicAudioTaskMode.StyleAndVoice };
        if (input.AudioTask is { Enabled: true } task)
        {
            task.Validate(e.Variation, staged: true);
            MusicAudioInputPolicy.ValidateExecution(task, e.Variation);
            if (scoreOnly || !task.UsesGenerator || input.FlashInput is not null)
                throw new InvalidDataException("Music.Transform.Unsupported");
            if (sample)
            {
                if (input.Wishes?.Instrumental == true || string.IsNullOrWhiteSpace(input.Lyrics))
                    throw new InvalidDataException("Music.Transform.FlashSampleWords");
                if (!string.IsNullOrWhiteSpace(input.Abc)) throw new InvalidDataException("Music.Transform.FlashScoreConflict");
            }
            else MusicFlashCoverScoreWorker.CheckScore(input.Abc);
        }
        object Sampling(string prefix) => new
        {
            temperature = e.Get(prefix + ".temperature"),
            top_p = e.Get(prefix + ".top_p"),
            top_k = e.Integer(prefix + ".top_k")
        };
        var body = JsonSerializer.SerializeToNode(new
        {
            caption = Caption(input),
            lyrics = input.Wishes?.Instrumental == true ? "" : input.Lyrics,
            duration = input.DurationAutomatic ? -1 : input.DurationSeconds,
            lm_seed = input.LanguageSeed, seed = input.SoundSeed,
            abc = !sample && (scoreOnly || e.Integer("abc") != 0 || !string.IsNullOrWhiteSpace(input.Abc)),
            score = scoreOnly ? "" : input.Abc,
            bpm = e.Integer("bpm"),
            steps = e.Integer("steps"),
            sampler = e.Integer("sampler") == 0 ? "ab3" : "euler",
            abc_sampling = Sampling("abc_sampling"),
            music_sampling = Sampling("semantic_sampling"),
            streaming = true, output_format = "wav16"
        })!.AsObject();
        if (input.FlashInput is not { } source) return body;
        if (scoreOnly) throw new InvalidDataException("Unexpected source when composing a score.");
        var replay = await ReadReplayAsync(source.ReplayPath, token);
        var codes = replay["music_tokens"]!.GetValue<string>();
        body["plan"] = replay["plan"]?.GetValue<string>() ?? "";
        body["score"] = replay["score"]?.GetValue<string>() ?? "";
        if (source.CutSeconds is { } cut)
        {
            if (!double.IsFinite(cut) || cut <= 0 || cut >= new FileInfo(source.LatentPath).Length / (128 * sizeof(float) * 25d))
                throw new InvalidDataException("Invalid ACE Music cut.");
            body["source_tokens"] = codes;
            body["source_start"] = 0;
            // Upstream floors a float to even 25 Hz frames. Protect an exact grid point from narrowing.
            body["source_end"] = MathF.BitIncrement((float)cut);
        }
        else
        {
            // Re-render all the selected take's codes. A manual time limit or ABC tempo
            // must not cause the native engine to rewrite the composition.
            var frames = ReadCodes(replay, "Music.Flash.SoundMissing").Length;
            if (new FileInfo(source.LatentPath).Length != (long)frames * MusicFlashResingRecipe.BytesPerFrame)
                throw new InvalidDataException("Music.Flash.SoundMissing");
            ApplyComposition(body, replay);
            body["duration"] = -1;
            body["music_tokens"] = codes;
        }
        return body;
    }

    internal static void ApplyComposition(JsonObject body, JsonObject saved)
    {
        var score = Text(saved, "score");
        var plan = Text(saved, "plan");
        body["score"] = score;
        body["abc"] = !string.IsNullOrWhiteSpace(score);
        body["plan"] = plan;
        var caption = Text(saved, "caption");
        if (!string.IsNullOrWhiteSpace(caption)) body["caption"] = caption;
        // A rounded tempo or key from ABC may differ from the original plan. Without these values
        // acemusic.cpp rewrites the plan and the rest of the vocal can drift.
        foreach (var line in plan.Split('\n'))
        {
            var colon = line.IndexOf(':');
            if (colon < 1) continue;
            var field = line[..colon];
            var text = line[(colon + 1)..].Trim();
            if (field == "bpm" && float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var bpm)
                && bpm is >= 0.08f and <= 300f) body[field] = bpm;
            else if (field is "keyscale" or "timesignature") body[field] = text;
        }
    }

    internal static void VerifySound(JsonObject request, JsonObject result)
    {
        foreach (var key in new[] { "seed", "lm_seed", "music_tokens" })
            if (request[key] is null || !JsonNode.DeepEquals(request[key], result[key]))
                throw new InvalidDataException("Music.Flash.SoundMismatch");
        foreach (var key in new[] { "plan", "score", "lyrics" })
            if (Text(request, key).TrimEnd() != Text(result, key).TrimEnd())
                throw new InvalidDataException("Music.Flash.SoundMismatch");
    }

    private static string Text(JsonObject body, string key) =>
        body[key] is JsonValue entry && entry.TryGetValue<string>(out var text) ? text : "";

    internal static int[] ReadCodes(JsonObject body, string error)
    {
        const int MaximumFrames = MusicFlashCatalog.MaximumDuration * MusicFlashResingRecipe.FramesPerSecond;
        var text = Text(body, "music_tokens");
        if (text.Length is 0 or > MaximumFrames * 6) throw new InvalidDataException(error);
        var fields = text.Split(',');
        if (fields.Length is < 2 or > MaximumFrames) throw new InvalidDataException(error);
        var codes = new int[fields.Length];
        for (var i = 0; i < fields.Length; i++)
            if (!int.TryParse(fields[i], NumberStyles.None, CultureInfo.InvariantCulture, out codes[i]) || codes[i] >= 32768)
                throw new InvalidDataException(error);
        return codes;
    }

    internal static async Task<JsonObject> ReadReplayAsync(string path, CancellationToken token)
    {
        await using var stream = File.OpenRead(path);
        if (stream.Length is <= 0 or > 2_097_152) throw new InvalidDataException("Invalid ACE Music replay size.");
        var json = (await JsonNode.ParseAsync(stream, cancellationToken: token))?.AsObject();
        if (json is null || string.IsNullOrWhiteSpace(json["music_tokens"]?.GetValue<string>()))
            throw new InvalidDataException("Missing ACE Music codes.");
        return json;
    }
}
