using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>Flash continues a locked prefix. For a vocal edit only the requested codes enter the second pass.</summary>
internal sealed class MusicFlashResingRecipe
{
    internal const int FramesPerSecond = 25;
    internal const int BytesPerFrame = 128 * sizeof(float);
    private const string Incomplete = "Music.Resing.DraftIncomplete";
    private const string Missing = "Music.Resing.NoRecipe";
    private readonly JsonObject _body;
    private readonly int[] _codes;
    private readonly string _latent;
    private readonly double _duration;

    private MusicFlashResingRecipe(JsonObject body, int[] codes, string latent, double duration)
    {
        _body = body;
        _codes = codes;
        _latent = latent;
        _duration = duration;
    }

    internal double Seconds => _codes.Length / (double)FramesPerSecond;

    internal static async Task<MusicFlashResingRecipe> LoadAsync(MusicGenerationJobs jobs, MusicResingSource source,
        MusicGenerationJob job, CancellationToken token)
    {
        if (job.Id != source.JobId || !MusicFlashCatalog.IsFlash(job.Variation) || job.Wishes?.Instrumental == true ||
            (uint)source.Variant >= (uint)job.Variants.Length ||
            job.Variants[source.Variant] is not { Completed: true, DurationSeconds: { } duration, FlashAssets: { } assets } take ||
            assets.GgmlRevision != MusicFlashRuntime.Ggml || assets.Adapter != MusicFlashRuntime.Adapter)
            throw new InvalidDataException(Missing);

        JsonObject saved;
        MusicFlashInput input;
        try
        {
            SafeUpdatePath.RejectLinks(jobs.Folder(source.JobId));
            input = await MusicFlashTakes.ResolveAsync(jobs, new(source.JobId, source.Variant, assets, null, null), token);
            saved = await MusicFlashRequest.ReadReplayAsync(input.ReplayPath, token);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException or JsonException)
        {
            throw new InvalidDataException(Missing, ex);
        }
        var codes = MusicFlashRequest.ReadCodes(saved, Missing);
        if (new FileInfo(input.LatentPath).Length != codes.Length * BytesPerFrame ||
            Math.Abs(duration - codes.Length / (double)FramesPerSecond) > 0.05)
            throw new InvalidDataException("Music.Resing.ClockMismatch");
        if (saved["seed"] is not JsonValue seed || !seed.TryGetValue<int>(out var value) || value != take.SoundSeed)
            throw new InvalidDataException(Missing);

        // Use the ordinary validated request for sampling, device-independent settings and fallback caption.
        // Only the original composition is taken from the replay. Never inherit a source, batch or output from it.
        var body = await MusicFlashRequest.CreateAsync(MusicGenerationRunner.BuildRequest(job, take), false, token);
        MusicFlashRequest.ApplyComposition(body, saved);
        return new(body, codes, input.LatentPath, duration);
    }

    internal string? SourcePath(MusicResingSpan span) => MusicFlashTakes.Cut(span.Start) > 0 ? _latent : null;

    internal JsonObject Draft(MusicResingSpan span, MusicFtwPrompt prompt, int seed, bool tail)
    {
        MusicFlashResingRange.Validate(span, _duration);
        if (tail != MusicFlashResingRange.IsTail(span))
            throw new InvalidDataException("Music.Resing.RangeInvalid");
        var body = Request(prompt, seed);
        var cut = MusicFlashTakes.Cut(span.Start);
        if (tail)
        {
            // The ending is a fresh performance. Do not prescribe the old score after the cut.
            body["abc"] = false;
            body["score"] = "";
            var limit = body["duration"]!.GetValue<int>();
            if (limit > 0 && limit <= cut) throw new InvalidDataException("Music.Resing.RangeInvalid");
            body["plan"] = cut == 0 ? "" : TailPlan(Text(body, "plan"), cut, limit);
        }
        else body["duration"] = -1;

        if (cut > 0)
        {
            body["source_tokens"] = string.Join(",", _codes);
            body["source_start"] = 0;
            body["source_end"] = MathF.BitIncrement((float)cut);
        }
        return body;
    }

    private string TailPlan(string plan, double cut, int limit)
    {
        // The announced duration is an estimate. A performance can run past it.
        // Keep automatic mode automatic and avoid a plan that ends before the new phrase begins.
        var lines = plan.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("duration:", StringComparison.Ordinal)) continue;
            if (limit > 0) lines[i] = "duration: " + limit.ToString(CultureInfo.InvariantCulture);
            else if (double.TryParse(lines[i].AsSpan(9), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
                && seconds <= cut)
                lines[i] = "duration: " + Math.Ceiling(Seconds).ToString(CultureInfo.InvariantCulture);
            break;
        }
        return string.Join('\n', lines);
    }

    internal JsonObject Replay(MusicResingSpan span, MusicFtwPrompt prompt, int seed, string draftReceipt)
    {
        var draft = ValidateCodes(Draft(span, prompt, seed, false), draftReceipt);
        // Only the locked prefix needs pairs of frames. The editable interval has a 25 Hz clock.
        var start = (int)Math.Round(span.Start * FramesPerSecond, MidpointRounding.AwayFromZero);
        var end = Math.Min(_codes.Length, (int)Math.Round(span.End * FramesPerSecond, MidpointRounding.AwayFromZero));
        if (start >= end || draft.Length < end ||
            draft.AsSpan(start, end - start).SequenceEqual(_codes.AsSpan(start, end - start)))
            throw new InvalidDataException(Incomplete);
        var joined = _codes.ToArray();
        draft.AsSpan(start, end - start).CopyTo(joined.AsSpan(start));
        var body = Request(prompt, seed);
        body["duration"] = -1;
        body["music_tokens"] = string.Join(",", joined);
        return body;
    }

    internal void ValidateRendered(JsonObject request, string fullReceipt) => ValidateCodes(request, fullReceipt);

    private int[] ValidateCodes(JsonObject request, string receipt)
    {
        if (receipt is not { Length: > 0 and <= 2_097_152 }) throw new InvalidDataException(Incomplete);
        JsonObject result;
        try { result = JsonNode.Parse(receipt) as JsonObject ?? throw new InvalidDataException(Incomplete); }
        catch (JsonException ex) { throw new InvalidDataException(Incomplete, ex); }
        foreach (var key in new[] { "seed", "lm_seed", "lyrics" })
            if (!JsonNode.DeepEquals(request[key], result[key])) throw new InvalidDataException(Incomplete);
        foreach (var key in new[] { "plan", "score" })
            if (Text(request, key).Trim() is { Length: > 0 } expected && Text(result, key).Trim() != expected)
                throw new InvalidDataException(Incomplete);
        var codes = MusicFlashRequest.ReadCodes(result, Incomplete);
        if (request.ContainsKey("music_tokens"))
        {
            if (Text(request, "music_tokens") != Text(result, "music_tokens")) throw new InvalidDataException(Incomplete);
        }
        else
        {
            var prefix = request["source_end"] is JsonValue end
                ? (int)MathF.Floor(end.GetValue<float>() * FramesPerSecond) / 2 * 2 : 0;
            if (prefix > _codes.Length || codes.Length <= prefix || !_codes.AsSpan(0, prefix).SequenceEqual(codes.AsSpan(0, prefix))
                || _codes.AsSpan().SequenceEqual(codes)) throw new InvalidDataException(Incomplete);
        }
        return codes;
    }

    private JsonObject Request(MusicFtwPrompt prompt, int seed)
    {
        if (string.IsNullOrWhiteSpace(prompt.Lyrics)) throw new InvalidDataException("Music.Resing.TextRequired");
        if (seed < 0) throw new InvalidDataException("Music.Resing.SeedInvalid");
        var body = (JsonObject)_body.DeepClone();
        body["lyrics"] = prompt.Lyrics;
        body["lm_seed"] = seed;
        return body;
    }

    private static string Text(JsonObject body, string key) =>
        body[key] is JsonValue entry && entry.TryGetValue<string>(out var text) ? text : "";

}
