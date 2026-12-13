using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using AIHub.Models;
using NAudio.Wave;

namespace AIHub.Services;

internal static class QwenSongTiming
{
    internal const string Provider = "Qwen3/zh-lines";
    private const string Operation = "Music.LyricsAlignment.Qwen";
    private const int MaxSeconds = 300;
    internal static string Version(bool transcribe) =>
        "zh-v1/transformers-5.15.1/" + QwenSongComponents.AlignRevision +
        (transcribe ? "/" + QwenSongComponents.AsrRevision : "/provided");

    internal static bool CanReuse(MusicTimedLyrics timing, ExternalSongRequest request)
    {
        if (timing.Provider == Provider) return timing.ProviderVersion == Version(request.Lyrics.Length == 0);
        // Keep verified complete author timings, but don't promote sparse Whisper matches to a full import.
        return request.Lyrics.Length != 0 && timing.Lines.Length > 0 &&
            timing.Lines.Length == MusicLyricsCtcProtocol.SourceRows(request.Lyrics).Length;
    }

    internal static string? Notice(MusicLyricsAlignmentResult result) => result.Diagnostics switch
    {
        "silence" => "ExternalSong.QwenSilence",
        "too_long" => "ExternalSong.QwenLong",
        "not_chinese" => "ExternalSong.QwenLanguage",
        "unreliable" => "ExternalSong.QwenUncertain",
        _ => null
    };

    // 40 ms frames, same absolute floor and minimum activity as the worker.
    // Reject empty tracks before acquiring any model, including on machines without Python.
    internal static bool HasSignal(string path, CancellationToken token)
    {
        using var audio = new WaveFileReader(path);
        if (audio.WaveFormat is not { Encoding: WaveFormatEncoding.Pcm, BitsPerSample: 16, SampleRate: 16000, Channels: 1 })
            throw new InvalidDataException("ExternalSong.InvalidAudio");
        var frame = new byte[640 * 2];
        var active = 0;
        while (audio.Read(frame, 0, frame.Length) == frame.Length)
        {
            token.ThrowIfCancellationRequested();
            long energy = 0;
            foreach (var sample in MemoryMarshal.Cast<byte, short>(frame.AsSpan())) energy += sample * sample;
            if (energy > 640 * Math.Pow(.00015 * 32768, 2) && ++active >= 5) return true;
        }
        return false;
    }

    internal static async Task<MusicLyricsAlignmentResult> AnalyzeAsync(ExternalSongRequest request, string stagedWave,
        string folder, double duration, IProgress<string>? progress, CancellationToken token,
        Func<long, CancellationToken, Task>? confirmDownload)
    {
        using var audit = ComponentAudit.CaptureOperation();
        var transcribe = request.Lyrics.Length == 0;
        var rows = MusicLyricsCtcProtocol.SourceRows(request.Lyrics);
        var work = Directory.CreateDirectory(Path.Combine(folder, "qwen-" + Guid.NewGuid().ToString("N"))).FullName;
        var wave = Path.Combine(work, "audio.wav");
        var input = Path.Combine(work, "request.json");
        var manager = new ComponentManager();
        try
        {
            progress?.Report("ExternalSong.QwenCheck");
            await MusicAudioRuntime.Default.PrepareAsync(token);
            await MusicAudioRuntime.Default.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-i", stagedWave,
                "-map", "0:a:0", "-map_metadata", "-1", "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", wave], token);
            if (!HasSignal(wave, token)) return Empty("silence");
            using (var audio = new WaveFileReader(wave))
                if (audio.TotalTime.TotalSeconds > MaxSeconds) return Empty("too_long");
            if (!transcribe && (rows.Length is 0 or > 500 || rows.Sum(r => r.Text.Length) > 12000 ||
                rows.Any(r => r.Text.Any(char.IsControl)))) return Empty("unreliable");

            progress?.Report("ExternalSong.Components");
            await QwenSongComponents.PrepareAsync(manager, transcribe, confirmDownload, token);
            var allowed = new HashSet<string> { HardwareRuntimeCatalog.PythonCpuId, HardwareRuntimeCatalog.PythonCudaId,
                HardwareRuntimeCatalog.PythonCuda128Id };
            var runtime = await ManagedPythonRuntime.ResolveAsync("auto", token, allowed);
            if (runtime.Device != "cpu" && runtime.FreeBytes < (transcribe ? 7L : 5L) * 1024 * 1024 * 1024)
                runtime = await ManagedPythonRuntime.ResolveAsync("cpu", token);
            for (;;)
            {
                var output = Path.Combine(work, runtime.Device == "cpu" ? "alignment-cpu.json" : "alignment.json");
                var job = new
                {
                    schema = 1, input = wave, output, device = runtime.Device,
                    lyrics = rows.Select(r => r.Text).ToArray(),
                    asr = transcribe ? QwenSongComponents.DirectoryFor(manager, QwenSongComponents.Asr) : null,
                    aligner = QwenSongComponents.DirectoryFor(manager, QwenSongComponents.Aligner),
                    import_roots = QwenSongComponents.ImportRoots(manager), dll_directories = Array.Empty<string>()
                };
                await File.WriteAllTextAsync(input, JsonSerializer.Serialize(job), token);
                progress?.Report(transcribe ? "ExternalSong.QwenAsr" : "ExternalSong.QwenAlign");
                Log("device=" + runtime.Device);
                var outcome = await MusicLyricsWorkerProcess.RunAsync(runtime.Python, QwenSongComponents.Script,
                    input, line => {
                        if (line.StartsWith("[Lyrics] Align", StringComparison.Ordinal)) progress?.Report("ExternalSong.QwenAlign");
                        if (line.StartsWith("[Lyrics", StringComparison.Ordinal)) Log(line);
                    }, token, Operation);
                if (outcome.ExitCode == 75 && runtime.Device != "cpu")
                {
                    runtime = await ManagedPythonRuntime.ResolveAsync("cpu", token);
                    continue;
                }
                if (outcome.ExitCode != 0)
                {
                    Log($"exit={outcome.ExitCode} " + outcome.Error);
                    throw new InvalidOperationException("ExternalSong.QwenFailed");
                }
                if (!File.Exists(output) || new FileInfo(output).Length > 4_000_000) throw Invalid();
                var result = Read(await File.ReadAllTextAsync(output, token), request.Lyrics, duration);
                Log(result.Diagnostics);
                return result;
            }
        }
        finally
        {
            File.Delete(input);
            File.Delete(wave);
        }

        MusicLyricsAlignmentResult Empty(string reason)
        {
            Log(reason);
            return Unavailable(duration, transcribe, reason);
        }
        static void Log(string message) => OwnedProcessRegistry.Log("external_song_alignment", Operation, detail: message);
    }

    private static InvalidDataException Invalid() => new("ExternalSong.InvalidAnalysis");
    private static MusicLyricsAlignmentResult Unavailable(double duration, bool transcribe, string reason) =>
        new(duration, Provider, Version(transcribe), "unavailable", [], reason) { Performance = new([]) };

    private sealed record Answer(int Schema, string Status, Segment[] Entries);
    private sealed record Segment(int Index, string Text, double Start, double End);

    internal static MusicLyricsAlignmentResult Read(string json, string lyrics, double duration)
    {
        Answer reply;
        try
        {
            reply = JsonSerializer.Deserialize<Answer>(json, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
                RespectNullableAnnotations = true
            }) ?? throw Invalid();
        }
        catch (JsonException) { throw Invalid(); }
        if (reply.Schema != 1 || reply.Entries.Length > 500 || !double.IsFinite(duration) || duration <= 0) throw Invalid();
        var transcribe = lyrics.Length == 0;
        if (reply.Status != "ok")
        {
            if (reply.Status is not ("silence" or "unreliable" or "not_chinese" or "too_long") || reply.Entries.Length != 0)
                throw Invalid();
            return Unavailable(duration, transcribe, reply.Status);
        }
        var rows = MusicLyricsCtcProtocol.SourceRows(lyrics);
        if (reply.Entries.Length == 0 || !transcribe && reply.Entries.Length * 2 < rows.Length) throw Invalid();
        var ranges = new List<MusicTimedLyricsLine>();
        var take = new List<MusicPerformedLine>();
        var previousIndex = -1;
        double previousEnd = 0;
        foreach (var line in reply.Entries)
        {
            if (line is null || string.IsNullOrWhiteSpace(line.Text) || line.Text.Any(char.IsControl) ||
                !double.IsFinite(line.Start) || !double.IsFinite(line.End) || line.Start < previousEnd ||
                line.End <= line.Start || line.Start >= duration || line.End > duration + .25) throw Invalid();
            var end = Math.Min(duration, line.End);
            if (transcribe)
            {
                if (line.Index != -1) throw Invalid();
                take.Add(new(line.Text, line.Start, end, MusicPerformedLine.Addition));
            }
            else
            {
                if (line.Index <= previousIndex || line.Index >= rows.Length) throw Invalid();
                var row = rows[line.Index];
                if (line.Text != row.Text) throw Invalid();
                previousIndex = line.Index;
                take.Add(new(row.Text, line.Start, end, MusicPerformedLine.Matched));
                ranges.Add(new(row.SourceStart, row.SourceLength, line.Start, end));
            }
            previousEnd = end;
        }
        var performance = new MusicLyricsPerformance(take.ToArray());
        performance.Validate(duration);
        var state = transcribe || take.Count == rows.Length ? "complete" : "partial";
        return new(duration, Provider, Version(transcribe), state, ranges.ToArray(),
            $"language=zh; timed={take.Count}; source={rows.Length}") { Performance = performance };
    }
}
