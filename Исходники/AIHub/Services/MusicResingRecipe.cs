using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services;

internal readonly record struct MusicResingSpan(double Start, double End)
{
    internal const double MinimumSeconds = 2;

    internal void Validate(double duration)
    {
        if (!double.IsFinite(Start) || !double.IsFinite(End) || !double.IsFinite(duration)
            || Start < 0 || End > duration + 0.0001 || End - Start + 0.0001 < MinimumSeconds)
            throw new InvalidDataException("Music.Resing.RangeInvalid");
    }
}

/// <summary>The saved Ruach request may predate the fields needed for acoustic replay.</summary>
internal sealed class MusicResingRecipe
{
    internal const int FramesPerSecond = 25;
    private static readonly string[] ReceiptFields =
    [
        "style", "lyrics", "abc", "duration", "lm_seed", "seed", "abc_seed", "plan_seed", "cfg_scale",
        "cfg_lyrics", "nar_pieces", "plan_retries", "steps", "solver", "cot", "score_guard"
    ];

    private readonly JsonObject _replay;
    private readonly int[] _tokens;
    private readonly double _lyricsGuidance;

    private MusicResingRecipe(JsonObject replay, int[] tokens, double lyricsGuidance)
    {
        _replay = replay;
        _tokens = tokens;
        _lyricsGuidance = lyricsGuidance;
    }

    internal double Seconds => _tokens.Length / (double)FramesPerSecond;

    internal static MusicResingRecipe Load(MusicGenerationJob job, MusicGenerationVariant variant)
    {
        if (!MusicFtwCatalog.IsFtw(job.Variation) || job.Wishes?.Instrumental == true
            || variant.ExecutionReceipt is not { Length: > 0 and <= 1_048_576 } text)
            throw new InvalidDataException("Music.Resing.NoRecipe");
        if (JsonNode.Parse(text) is not JsonObject saved)
            throw new InvalidDataException("Music.Resing.NoRecipe");
        var tokens = ReadTokens(saved);
        var replay = new JsonObject();
        foreach (var key in ReceiptFields)
            if (saved[key] is { } value) replay[key] = value.DeepClone();
        replay["seed"] ??= (long)variant.SoundSeed;
        replay["steps"] ??= job.Expert.Integer("steps");
        replay["solver"] ??= job.Expert.StudioSolver == "ab2" ? "multistep" : "midpoint";
        replay["cfg_scale"] ??= job.Expert.Get("cfg_scale");
        replay["cfg_lyrics"] ??= job.Expert.Ftw is { SeparateLyricsGuidance: true } expert ? expert.LyricsGuidance : -1;
        replay["output_format"] = "wav16";
        replay["lm_batch_size"] = 1;
        replay["synth_batch_size"] = 1;
        if (replay["seed"] is not JsonValue seed || !seed.TryGetValue<long>(out var valueSeed) || valueSeed < 0)
            throw new InvalidDataException("Music.Resing.NoRecipe");
        return new(replay, tokens, replay["cfg_lyrics"]!.GetValue<double>());
    }

    internal JsonObject Draft(MusicResingSpan span, MusicFtwPrompt prompt, int seed, double? guidance)
    {
        var (start, _) = TokenRange(span);
        var body = (JsonObject)_replay.DeepClone();
        body["style"] = prompt.Style;
        body["lyrics"] = prompt.Lyrics;
        body["lm_seed"] = seed;
        body["duration"] = Math.Min(MusicFtwCatalog.MaximumSeconds, Math.Round(span.End + 6, 1));
        body["cot"] = string.IsNullOrWhiteSpace(body["abc"]?.GetValue<string>()) ? "off" : "full";
        body["nar_pieces"] = true;
        body["cfg_lyrics"] = guidance ?? _lyricsGuidance;
        if (start > 0) body["semantic_keep"] = string.Join(",", _tokens.AsSpan(0, start).ToArray());
        return body;
    }

    internal JsonObject Replay(MusicResingSpan span, MusicFtwPrompt prompt, int seed, double? guidance, string draftReceipt)
    {
        var (start, end) = TokenRange(span);
        if (JsonNode.Parse(draftReceipt) is not JsonObject saved)
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        var draft = ReadTokens(saved);
        if (draft.Length < end || !_tokens.AsSpan(0, start).SequenceEqual(draft.AsSpan(0, start)))
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        var joined = _tokens.ToArray();
        draft.AsSpan(start, end - start).CopyTo(joined.AsSpan(start));
        var body = (JsonObject)_replay.DeepClone();
        body["lyrics"] = prompt.Lyrics;
        body["lm_seed"] = seed;
        body["semantic_tokens"] = string.Join(",", joined);
        body["duration"] = Seconds;
        body["cfg_lyrics"] = guidance ?? _lyricsGuidance;
        return body;
    }

    private (int Start, int End) TokenRange(MusicResingSpan span)
    {
        span.Validate(Seconds + 0.05);
        var start = (int)Math.Round(span.Start * FramesPerSecond, MidpointRounding.AwayFromZero);
        var end = Math.Min(_tokens.Length, (int)Math.Round(span.End * FramesPerSecond, MidpointRounding.AwayFromZero));
        if (end <= start) throw new InvalidDataException("Music.Resing.RangeInvalid");
        return (start, end);
    }

    private static int[] ReadTokens(JsonObject receipt)
    {
        if (receipt["semantic_tokens"] is not JsonValue value || !value.TryGetValue<string>(out var csv))
            throw new InvalidDataException("Music.Resing.NoRecipe");
        var parts = csv.Split(',');
        if (parts.Length is < 50 or > MusicFtwCatalog.MaximumSeconds * FramesPerSecond + 25)
            throw new InvalidDataException("Music.Resing.NoRecipe");
        var codes = new int[parts.Length];
        for (var index = 0; index < parts.Length; index++)
            if (!int.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out codes[index]))
                throw new InvalidDataException("Music.Resing.NoRecipe");
        return codes;
    }
}
