using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>One music job, three independent choices. No model or runtime is loaded outside its native worker.</summary>
internal sealed partial class MusicHybridWorker(string modelsRoot) : IMusicYueWorker, IMusicPreviewSource
{
    public event Action<string>? Log;
    public event Action<int, string>? Step;
    public event Action<byte[], double, bool>? Preview;
    public string? LastHardware { get; private set; }
    public string? LastRuntimePack { get; private set; }
    public string? LastRequestReceipt { get; private set; }

    public Task PlanAsync(string model, MusicYueRequest request, string requestPath, string planPath, CancellationToken token) =>
        throw new NotSupportedException("The hybrid checks and saves its own score inside the generation job.");

    public async Task SynthesizeAsync(string model, string decoder, MusicYueRequest request, string requestPath,
        string outputPath, CancellationToken token)
    {
        LastHardware = LastRuntimePack = LastRequestReceipt = null;
        _ftwTokenizer = null;
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(Emit);
        request.Validate();
        if (request.EffectiveExpert.Hybrid is not { } settings || request.FlashInput is not null ||
            request.AudioTask is { Enabled: true } || request.Loras.Length != 0 || !string.IsNullOrEmpty(request.Abc))
            throw new InvalidDataException("Music.Hybrid.InvalidSettings");
        var input = request with
        {
            Style = MusicFlashRequest.Caption(request),
            Lyrics = request.Wishes?.Instrumental == true ? "" : request.Lyrics
        };
        var stages = new Stages(this, settings);
        var folder = Path.GetDirectoryName(Path.GetFullPath(outputPath))!;
        SafeUpdatePath.RejectLinks(folder);
        var stage = Path.Combine(folder, "hybrid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            token.ThrowIfCancellationRequested();
            var (score, scoreKey) = await ComposeAsync(input, settings, requestPath, stage, stages, token);
            token.ThrowIfCancellationRequested();
            var withScore = input with { Abc = score.Abc };
            var key = PerformanceKey(scoreKey, score, settings);
            var (take, audio) = await PerformAsync(withScore, settings, requestPath, key, stage, stages, token);
            token.ThrowIfCancellationRequested();
            if (audio is null)
                audio = await SoundAsync(withScore, settings, take, stage, stages, token);

            VerifyAudio(audio, take.Frames);
            token.ThrowIfCancellationRequested();
            File.Move(audio, outputPath);
            LastRuntimePack = MusicHybridSettings.RuntimePack;
            stages.Done(3);
            LastRequestReceipt = JsonSerializer.Serialize(new
            {
                hybrid = settings, model = MusicHybridCatalog.Variation, revision = MusicHybridCatalog.Revision,
                flash = MusicFlashCatalog.ModelRevision, ftw = MusicFtwCatalog.Revision,
                decoder = settings.DecoderRevision, runtime = MusicHybridSettings.RuntimeRevision,
                lm_seed = input.LanguageSeed, seed = input.SoundSeed, abc = score.Abc,
                score_sha256 = HashText(score.Abc), take.Style, code_rate = Hz,
                frames = take.Frames, codes_sha256 = take.CodeHash, duration = take.Frames / (double)Hz,
                steps_seconds = stages.Seconds, reused = stages.Reused
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch
        {
            if (!token.IsCancellationRequested) stages.Fail();
            throw;
        }
        finally
        {
            _ftwTokenizer = null;
            try
            {
                SafeUpdatePath.RejectLinks(stage);
                // Only known workers write files directly under this private, per-attempt folder.
                foreach (var path in Directory.EnumerateFiles(stage)) File.Delete(path);
                Directory.Delete(stage);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { Emit("[Hybrid] Temporary data: " + ex.Message); }
        }
    }

    private async Task<(Score Score, string Key)> ComposeAsync(MusicYueRequest input, MusicHybridSettings settings,
        string requestPath, string stage, Stages status, CancellationToken token)
    {
        var path = requestPath + ScoreFile;
        var key = ScoreKey(input, settings, MusicFlashCatalog.RuntimeRevision);
        var saved = await ReadAsync<Score>(path, null, token);
        if (saved is not null)
        {
            // Validate every bound input against one complete profile. Keep the matching key for the code file.
            if (saved.Input != key && saved.Input != ScoreKey(input, settings, MusicFlashCatalog.PreviousRevision))
                throw new InvalidDataException(Mismatch);
            ValidateScore(saved.Data.Abc);
            status.Done(1, reused: true);
            return (saved.Data, saved.Input);
        }
        if (File.Exists(requestPath + CodesFile)) throw new InvalidDataException(Mismatch);
        status.Start(1);
        var prefix = Path.Combine(stage, "score");
        var result = settings.PlanFtw
            ? await FtwAsync(input, prefix, true, false, null, Emit, token)
            : await FlashAsync(input, prefix, true, false, null, Emit, token);
        var abc = Text(result, settings.PlanFtw ? "abc" : "score");
        ValidateScore(abc);
        var groups = 0;
        if (settings.ShortIntro && !string.IsNullOrWhiteSpace(input.Lyrics))
            abc = ShortenIntro(abc, out groups);
        var score = new Score(abc, groups);
        await SaveAsync(path, key, score, token);
        Emit($"[Hybrid] ABC {HashText(abc)} · intro groups removed: {groups}");
        status.Done(1);
        return (score, key);
    }

    private async Task<(Performance Take, string? Audio)> PerformAsync(MusicYueRequest input, MusicHybridSettings settings,
        string requestPath, string key, string stage, Stages status, CancellationToken token)
    {
        var path = requestPath + CodesFile;
        var saved = await ReadAsync<Performance>(path, key, token);
        if (saved is not null)
        {
            ValidateCodes(saved.Data);
            status.Done(2, reused: true);
            return (saved.Data, null);
        }

        status.Start(2);
        var ftw = settings.PerformanceFtw;
        var combined = settings.SoundFtw == ftw;
        var style = ftw && settings.FlashStyle
            ? await ExpandStyleAsync(input, Path.Combine(stage, "style"), token) : input.Style;
        var prefix = Path.Combine(stage, "performance");
        var audio = prefix + ".wav";
        var result = ftw
            ? await FtwAsync(input with { Style = style }, prefix, false, combined, null, OnLog, token)
            : await FlashAsync(input, prefix, false, combined, null, OnLog, token);
        if (Text(result, ftw ? "abc" : "score").ReplaceLineEndings("\n").TrimEnd() != input.Abc.ReplaceLineEndings("\n").TrimEnd())
            throw new InvalidDataException(Invalid);
        var codes = Text(result, ftw ? "semantic_tokens" : "music_tokens");
        var take = new Performance(codes, style, Text(result, "plan"), CountCodes(codes), HashText(codes));
        VerifyAudio(audio, take.Frames);
        await SaveAsync(path, key, take, token);
        Emit($"[Hybrid] ABC confirmed · {take.Frames} codes at {Hz} Hz · {take.CodeHash}");
        status.Done(2);
        return (take, combined ? audio : null);

        void OnLog(string line)
        {
            if (combined && line.StartsWith(ftw ? "[AR] Semantic: " : "[LM] Music: ", StringComparison.Ordinal))
                status.MarkCodes();
            // The native renderer may be running alongside the LM. The saved
            // replay, not an estimated clock, confirms both stages at the end.
            if (combined && line.StartsWith(ftw ? "[NAR] " : "[Render] ", StringComparison.Ordinal))
                status.Start(3);
            Emit(line);
        }
    }

    private async Task<string> SoundAsync(MusicYueRequest input, MusicHybridSettings settings, Performance take,
        string stage, Stages status, CancellationToken token)
    {
        status.Start(3);
        var prefix = Path.Combine(stage, "sound");
        var ftw = settings.SoundFtw;
        var result = ftw
            ? await FtwAsync(input with { Style = take.Style }, prefix, false, true, take, Emit, token)
            : await FlashAsync(input, prefix, false, true, take, Emit, token);
        if (Text(result, ftw ? "semantic_tokens" : "music_tokens") != take.Codes)
            throw new InvalidDataException(Invalid);
        Emit($"[Hybrid] All {take.Frames} codes confirmed · {take.CodeHash}");
        return prefix + ".wav";
    }

    private void Emit(string line) => Log?.Invoke(line);
}
