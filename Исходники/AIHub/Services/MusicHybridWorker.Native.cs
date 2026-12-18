using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services;

internal sealed partial class MusicHybridWorker
{
    private MusicTokenizer? _ftwTokenizer;
    private const string FtwId = MusicFtwCatalog.Bf16;

    private async Task<JsonObject> FlashAsync(MusicYueRequest input, string prefix, bool planOnly, bool final,
        Performance? reuse, Action<string> log, CancellationToken token)
    {
        var expert = MusicFlashCatalog.Defaults();
        if (final) expert.Values["steps"] = input.EffectiveExpert.Hybrid!.FlashSteps;
        var worker = new MusicFlashWorker(modelsRoot);
        worker.Log += log;
        if (final && Preview is not null) worker.Preview += Preview;
        var request = input with { Expert = expert, UseNativeDurationPolicy = true };
        var file = prefix + ".request.json";
        var audio = prefix + ".wav";
        var model = MusicFlashCatalog.Cards(modelsRoot).Single().InstallDirectory;
        if (planOnly)
            await worker.PlanAsync(model, request, file, prefix + ".abc", token);
        else if (reuse is null)
            await worker.SynthesizeAsync(model, model, request, file, audio, token);
        else
        {
            var body = await MusicFlashRequest.CreateAsync(request with { Abc = "" }, false, token);
            if (reuse.Plan.Length > 0)
                MusicFlashRequest.ApplyComposition(body, new JsonObject
                {
                    ["score"] = input.Abc, ["plan"] = reuse.Plan, ["caption"] = reuse.Style
                });
            body["duration"] = -1;
            body["music_tokens"] = reuse.Codes;
            await worker.RenderPreparedAsync(body, file, audio, null, token);
        }

        LastHardware = worker.LastHardware;
        if (planOnly) return new JsonObject { ["score"] = await File.ReadAllTextAsync(prefix + ".abc", token) };
        // The small public Flash receipt deliberately omits codes. Its verified
        // replay file still carries every frame in order.
        return await MusicFlashRequest.ReadReplayAsync(prefix + ".replay.json", token);
    }

    private async Task<JsonObject> FtwAsync(MusicYueRequest input, string prefix, bool planOnly, bool final,
        Performance? reuse, Action<string> log, CancellationToken token)
    {
        var model = MusicModelVariants.Artifact(modelsRoot, FtwId, FtwId);
        if (_ftwTokenizer is null)
        {
            await MusicFtwWorker.VerifyAsync(modelsRoot, FtwId, token);
            _ftwTokenizer = await Task.Run(() => new MusicTokenizer(MusicTokenizerMetadata.Read(model, token)), token);
        }
        var decoder = final && input.EffectiveExpert.Hybrid!.StudioDecoder
            ? await StudioDecoderAsync(token) : MusicFtwDecoders.PathFor(modelsRoot, MusicFtwDecoder.X3V1);
        var settings = new MusicFtwSettings { ScoreSeed = input.LanguageSeed };
        var expert = MusicFtwCatalog.Defaults(FtwId) with { Ftw = settings };
        if (reuse is not null) expert.Values["cot"] = 2;
        var request = input with
        {
            Expert = expert, Abc = reuse is null ? input.Abc : "", UseNativeDurationPolicy = true,
            DurationSeconds = reuse is null ? input.DurationSeconds : (int)Math.Ceiling(reuse.Frames / (double)Hz)
        };
        request.CheckContext(_ftwTokenizer, token);
        var body = JsonSerializer.SerializeToNode(MusicFtwWorker.BuildNativeRequest(request, settings))!.AsObject();
        if (planOnly) body["plan_only"] = true;
        if (reuse is not null)
        {
            body["semantic_tokens"] = reuse.Codes;
            body["duration"] = reuse.Frames / (double)Hz;
        }
        var worker = new MusicFtwWorker(modelsRoot, FtwId);
        worker.Log += log;
        var scorePath = planOnly ? prefix + ".abc" : null;
        await worker.RenderPreparedAsync(model, decoder, body, prefix + ".request.json", prefix + ".wav",
            scorePath, settings.SeparateLyricsGuidance, token);
        LastHardware = worker.LastHardware;
        if (worker.LastRequestReceipt is not { } json || JsonNode.Parse(json) is not JsonObject replay)
            throw new InvalidDataException("Music.Ftw.MissingReceipt");
        if (scorePath is not null && Text(replay, "abc").TrimEnd() != (await File.ReadAllTextAsync(scorePath, token)).TrimEnd())
            throw new InvalidDataException(Invalid);
        return replay;
    }

    private async Task<string> StudioDecoderAsync(CancellationToken token)
    {
        var card = MusicComponentCatalog.CreateCards(modelsRoot).Single(c => c.ModelArtifactId == MusicComponentCatalog.DecoderId);
        var file = card.Files.Single();
        var path = Path.Combine(card.InstallDirectory, file.RelativePath);
        if (!File.Exists(path)) throw new FileNotFoundException("Music.Hybrid.DecoderMissing");
        await ComponentLicenseGate.EnsureAsync(card.ModelArtifactId, token);
        await RuntimeFileAudit.VerifyAsync(card.ModelArtifactId, card.InstallDirectory, card.Revision,
            [new(file.RelativePath, file.SizeBytes, file.Sha256)], token);
        return path;
    }

    private async Task<string> ExpandStyleAsync(MusicYueRequest input, string prefix, CancellationToken token)
    {
        // This revision's --score-only ignores --plan. A short throwaway pass
        // returns the expanded caption without synthesizing the whole song.
        var watch = Stopwatch.StartNew();
        var probe = input with { DurationAutomatic = false, DurationSeconds = 1, Abc = "" };
        var result = await FlashAsync(probe, prefix, false, false, null, Emit, token);
        var style = CaptionFromPlan(Text(result, "plan"));
        Emit($"[Hybrid] Flash style: {watch.Elapsed.TotalSeconds:F2} s");
        return style;
    }

    internal static string CaptionFromPlan(string plan)
    {
        var words = new List<string>();
        var caption = false;
        foreach (var line in plan.ReplaceLineEndings("\n").Split('\n'))
        {
            if (!caption)
            {
                if (!line.StartsWith("caption:", StringComparison.Ordinal)) continue;
                caption = true;
                words.Add(line["caption:".Length..].Trim());
            }
            else if (line.Length > 0 && char.IsWhiteSpace(line[0])) words.Add(line.Trim());
            else break;
        }
        var style = string.Join(' ', words).Trim();
        if (style.Length == 0) throw new InvalidDataException("Music.Hybrid.StyleMissing");
        return style;
    }
}
