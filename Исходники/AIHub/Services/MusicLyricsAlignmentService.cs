using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services;

/// <summary>Offline performed-word recognition; compatible managed GPU first, CPU fallback.</summary>
public sealed class MusicLyricsAlignmentService(ComponentManager? components = null, MusicAudioRuntime? audio = null)
{
    public const string Provider = "GigaAM-Multilingual-v2-RNNT";
    internal const string RetiredCtcProvider = "GigaAM-v3-CTC/whole-line-search";
    internal const string RetiredCtcVersion = "v3_ctc@7447938d791c4f3e643386ee22c33777004293a5/whole-line-1";
    public const string LegacyProvider = "whisper.cpp/source-occurrence-match";
    public const string MatcherVersion = "gigaam-performed-mix-3";
    public const string ProviderVersion = "multilingual_v2_rnnt@" + MusicLyricsComponentCatalog.SourceRevision + "/full-mix-2";
    public static readonly string[] RequiredComponents = [.. MusicLyricsComponentCatalog.ComponentIds];
    public event Action<string>? Log;
    private readonly ComponentManager _components = components ?? new();
    private readonly MusicAudioRuntime _audio = audio ?? MusicAudioRuntime.Default;

    public Task<MusicLyricsAlignmentResult> AlignAsync(string audioPath, string lyrics, string workDirectory, CancellationToken token,
        string speechLanguage = "auto", string? corroboratingVoice = null) =>
        AlignCoreAsync(audioPath, lyrics, workDirectory, token, speechLanguage, corroboratingVoice, false, null);

    internal Task<MusicLyricsAlignmentResult> AlignFlashAsync(string audioPath, string lyrics, string workDirectory,
        CancellationToken token, string speechLanguage, string? corroboratingVoice) =>
        AlignCoreAsync(audioPath, lyrics, workDirectory, token, speechLanguage, corroboratingVoice, false, null, reuseProbe: true);

    internal Task<MusicLyricsAlignmentResult> AlignExternalAsync(string audioPath, string lyrics, string workDirectory,
        IProgress<string>? progress, CancellationToken token) =>
        AlignCoreAsync(audioPath, lyrics, workDirectory, token, "auto", null, true, progress);

    private async Task<MusicLyricsAlignmentResult> AlignCoreAsync(string audioPath, string lyrics, string workDirectory,
        CancellationToken token, string speechLanguage, string? corroboratingVoice, bool external, IProgress<string>? stages, bool reuseProbe = false)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(line => Log?.Invoke(line));
        audioPath = Path.GetFullPath(audioPath);
        if (!File.Exists(audioPath)) throw new FileNotFoundException("Lyrics alignment audio is missing.", audioPath);
        if (!external && string.IsNullOrWhiteSpace(lyrics)) throw new InvalidDataException("No source lyrics to align.");
        if (speechLanguage != "auto" && (speechLanguage.Length is < 2 or > 3 || !speechLanguage.All(char.IsAsciiLetterLower)))
            throw new ArgumentException("Invalid lyrics language.", nameof(speechLanguage));
        var root = Path.GetFullPath(workDirectory);
        Directory.CreateDirectory(root);
        var attempt = Path.Combine(root, "attempt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(attempt);
        var wave = Path.Combine(attempt, "audio.wav"); var resultPath = Path.Combine(attempt, "alignment.json");
        var voiceWave = corroboratingVoice is null ? null : Path.Combine(attempt, "voice.wav");
        var logs = new StringBuilder();
        void Emit(string message) {
            lock (logs) { if (logs.Length < 1_000_000) logs.AppendLine(message); }
            try { Log?.Invoke(message); }
            catch (Exception error) { OwnedProcessRegistry.Log("music_log_callback_failed", "Music.LyricsAlignment", detail: error.GetType().Name); }
        }
        var stopwatch = Stopwatch.StartNew();
        try
        {
            stages?.Report("ExternalSong.Components");
            // The host's usual acknowledgement gate remains active for acquisition and use.
            var progress = new AlignmentProgress(p => Emit($"[Lyrics prepare] {p.ComponentId}: {p.Stage} {p.DownloadedBytes}/{p.TotalBytes}"));
            await MusicLyricsComponentCatalog.PrepareAsync(true, progress, token);
            await MusicLyricsComponentCatalog.VerifyAsync(_components, token);
            await using var shared = new MusicLyricsWorkerProcess(Emit);
            var runtime = await ManagedPythonRuntime.ResolveAsync("auto", token, MusicLyricsDevicePolicy.Profiles, Emit,
                singleProfileProbe: reuseProbe ? shared.ProbeAsync : null);
            if (runtime.Device != "cpu" && runtime.FreeBytes < MusicLyricsDevicePolicy.MinimumGpuFreeBytes) {
                Emit($"[Lyrics hardware] {runtime.Device}: free={runtime.FreeBytes}, requiredReserve={MusicLyricsDevicePolicy.MinimumGpuFreeBytes}; CPU fallback.");
                runtime = await ManagedPythonRuntime.ResolveAsync("cpu", token, log: Emit);
            }
            Emit($"[Lyrics hardware] selected={runtime.Device}; profile={runtime.Entry.Id}; reason={runtime.Reason}");
            var script = MusicLyricsComponentCatalog.WorkerPath;
            await _audio.PrepareAsync(token);
            using var probe = JsonDocument.Parse(await _audio.RunAsync(true,
                ["-v", "error", "-show_entries", "format=duration", "-of", "json", audioPath], token));
            var duration = double.Parse(probe.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
            if (!double.IsFinite(duration) || duration is <= 0 or > 1800) throw new InvalidDataException("Audio duration exceeds the alignment limit.");
            Emit("[Lyrics] Decode full mix to mono PCM16/16 kHz; GigaAM Multilingual v2.");
            await Decode(audioPath, wave);
            stages?.Report("ExternalSong.Recognizing");
            if (corroboratingVoice is not null)
            {
                try { await Decode(corroboratingVoice, voiceWave!); }
                catch (Exception error) when (error is IOException or InvalidOperationException or UnauthorizedAccessException)
                {
                    Emit("[Lyrics] Isolated vocal could not be decoded; use the verified full mix.");
                    voiceWave = null;
                }
            }
            for (var retry = 0; retry < 2; retry++) {
                var requestPath = Path.Combine(attempt, $"request-{retry}.json");
                await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(new {
                    schema = 2, audio = wave, voice = voiceWave,
                    source_hash = MusicTimedLyrics.HashLyrics(lyrics), duration_seconds = duration, speech_language = speechLanguage,
                    assets = MusicLyricsComponentCatalog.GetModelFiles(_components),
                    import_roots = MusicLyricsComponentCatalog.GetImportRoots(_components), output = resultPath,
                    device = runtime.Device, component_audit_prepared = true,
                    threads = Math.Clamp(Environment.ProcessorCount / 2, 1, 8), provider = Provider, version = ProviderVersion }), Encoding.UTF8, token);
                var outcome = retry == 0 && shared.Ready
                    ? await shared.ContinueAsync(runtime, requestPath, token)
                    : await MusicLyricsWorkerProcess.RunAsync(runtime.Python, script, requestPath, Emit, token);
                if (retry == 0 && !MusicGenerationRunner.IsLyricsRetry && MusicLyricsDevicePolicy.CanRetryOnCpu(runtime.Device, outcome.ExitCode, outcome.Error, token.IsCancellationRequested)) {
                    Reports.ReportEvents.LyricsSyncWorkerExit();
                    // A failed GPU process can leave complete-looking JSON. The CPU
                    // attempt must produce its own evidence even when it exits cleanly.
                    if (File.Exists(resultPath)) File.Move(resultPath, Path.Combine(attempt, "alignment-gpu.json"));
                    Emit("[Lyrics hardware] GPU worker exited with a recoverable hardware error; retry once on CPU.");
                    runtime = await ManagedPythonRuntime.ResolveAsync("cpu", token, log: Emit);
                    continue;
                }
                var resultExists = File.Exists(resultPath);
                if (outcome.ExitCode != 0 || !resultExists)
                {
                    OwnedProcessRegistry.Log("music_alignment_failed", "Music.LyricsAlignment",
                        detail: $"exit={outcome.ExitCode} result={resultExists} fallback={retry != 0}");
                    const string detail = "Lyrics acoustic search failed; see the saved worker log.";
                    throw VideoGenerationWorkerCrashException.UsesDurableRetry
                        ? VideoGenerationWorkerCrashException.FromExit(outcome.ExitCode, detail)
                        : new MusicLyricsWorkerException(outcome.ExitCode, canRetry: retry == 0 && outcome.ExitCode != 42);
                }
                if (new FileInfo(resultPath).Length > 16_777_216) throw new InvalidDataException("Oversized acoustic result.");
                var json = await File.ReadAllTextAsync(resultPath, token);
                stages?.Report("ExternalSong.Timing");
                var result = MusicLyricsRnnProtocol.Read(json, lyrics, duration);
                Emit($"[Lyrics] {result.State}; elapsed={stopwatch.Elapsed.TotalSeconds:F2}s; {result.Diagnostics}");
                return result;
            }
            throw new IOException("Lyrics acoustic device attempts were exhausted.");
        }
        finally
        {
            if (File.Exists(wave)) File.Delete(wave);
            if (voiceWave is not null && File.Exists(voiceWave)) File.Delete(voiceWave);
            // Preserve real inputs, acoustic evidence, result and diagnostics for the durable operation.
            string text; lock (logs) text = logs.ToString();
            await File.WriteAllTextAsync(Path.Combine(attempt, "worker.log"), text, Encoding.UTF8, CancellationToken.None);
        }
        Task<string> Decode(string source, string destination) => _audio.RunAsync(false,
            ["-nostdin", "-v", "error", "-n", "-i", source, "-map", "0:a:0", "-map_metadata", "-1",
             "-c:a", "pcm_s16le", "-ar", "16000", "-ac", "1", "-f", "wav", destination], token);
    }

    public static MusicLyricsAlignmentResult MatchRecognition(string json, string lyrics, double duration, string version)
    {
        var words = MusicLyricsAlignmentMatcher.ReadWhisperJson(json, duration);
        var baseline = MusicLyricsAlignmentMatcher.Match(lyrics, words, duration, LegacyProvider, version);
        return MusicLyricsPhraseMatcher.Match(json, lyrics, baseline);
    }

    private sealed class AlignmentProgress(Action<ComponentDownloadProgress> report) : IProgress<ComponentDownloadProgress>
    {
        public void Report(ComponentDownloadProgress value) => report(value);
    }

}
