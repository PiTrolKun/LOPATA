using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services;

/// <summary>One owned acemusic.cpp process. Only finalized audio windows enter the preview pipe.</summary>
public sealed class MusicFlashWorker(string modelsRoot) : IMusicYueWorker, IMusicPreviewSource
{
    public event Action<string>? Log;
    public event Action<byte[], double, bool>? Preview;
    public string? LastHardware { get; private set; }
    public string? LastRuntimePack { get; private set; }
    public string? LastRequestReceipt { get; private set; }

    public Task PlanAsync(string model, MusicYueRequest request, string requestPath, string planPath, CancellationToken token) =>
        RunAsync(model, request, requestPath, planPath, true, token);

    public Task SynthesizeAsync(string model, string decoder, MusicYueRequest request, string requestPath, string outputPath, CancellationToken token) =>
        RunAsync(model, request, requestPath, outputPath, false, token);

    internal static string NativePath(string path)
    {
        var full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    private async Task RunAsync(string model, MusicYueRequest request, string requestPath, string output, bool scoreOnly, CancellationToken token)
    {
        LastRequestReceipt = LastHardware = LastRuntimePack = null;
        var body = await MusicFlashRequest.CreateAsync(request, scoreOnly, token);
        var sourcePath = request.FlashInput is { CutSeconds: not null } source ? source.LatentPath : null;
        await RenderAsync(model, body, requestPath, output, scoreOnly, sourcePath, token,
            audioTask: request.AudioTask is { Enabled: true } task ? task : null);
    }

    internal async Task RenderPreparedAsync(JsonObject body, string requestPath, string outputPath,
        string? sourcePath, CancellationToken token)
    {
        LastRequestReceipt = LastHardware = LastRuntimePack = null;
        if (body.ContainsKey("source_tokens") != (sourcePath is not null))
            throw new InvalidDataException("Music.Resing.DraftIncomplete");
        var model = MusicFlashCatalog.Cards(modelsRoot).Single().InstallDirectory;
        if (sourcePath is null)
        {
            await RenderAsync(model, body, requestPath, outputPath, false, null, token, resing: true);
            return;
        }

        // The native renderer crossfades up to 10.24 seconds of *old* audio after the cut.
        // Supply only the locked prefix so the new lyrics can start at the selected point.
        var prefix = requestPath + ".source.vae";
        var file = new FileStream(prefix, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            await using (file)
                await CopyPrefixAsync(sourcePath, file, body, token);
            await RenderAsync(model, body, requestPath, outputPath, false, prefix, token, resing: true);
        }
        finally { File.Delete(prefix); }
    }

    internal static async Task CopyPrefixAsync(string sourcePath, Stream destination, JsonObject body, CancellationToken token)
    {
        if (body["source_end"] is not JsonValue end || !end.TryGetValue<float>(out var cut) ||
            !float.IsFinite(cut) || cut <= 0 || cut > MusicFlashCatalog.MaximumDuration)
            throw new InvalidDataException("Music.Resing.RangeInvalid");
        var frames = (int)MathF.Floor(cut * MusicFlashResingRecipe.FramesPerSecond) / 2 * 2;
        var size = frames * MusicFlashResingRecipe.BytesPerFrame;
        await using var source = File.OpenRead(sourcePath);
        if (size == 0 || size >= source.Length || source.Length % MusicFlashResingRecipe.BytesPerFrame != 0)
            throw new InvalidDataException("Music.Resing.ClockMismatch");
        var data = new byte[size];
        await source.ReadExactlyAsync(data, token);
        await destination.WriteAsync(data, token);
    }

    private async Task RenderAsync(string model, JsonObject body, string requestPath, string output,
        bool scoreOnly, string? sourcePath, CancellationToken token, bool resing = false, MusicAudioTask? audioTask = null)
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(Emit);
        await ComponentLicenseGate.EnsureAsync(MusicFlashCatalog.Components, token);
        var directory = await MusicFlashRuntime.VerifyModelsAsync(modelsRoot, token);
        if (!string.Equals(Path.GetFullPath(model), Path.GetFullPath(directory), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected Flash model directory.");
        await MusicFlashRuntime.VerifyAsync(token);
        var replay = Path.ChangeExtension(output, ".json");
        var latent = Path.ChangeExtension(output, ".vae");
        var savedReplay = Path.ChangeExtension(output, ".replay.json");
        if (File.Exists(output) || (!scoreOnly && (File.Exists(replay) || File.Exists(latent) || File.Exists(savedReplay) ||
            string.Equals(replay, requestPath, StringComparison.OrdinalIgnoreCase))))
            throw new IOException("Flash stage output already exists.");
        using var sample = audioTask is not { Mode: MusicAudioTaskMode.StyleAndVoice } ? null :
            await MusicFlashRecording.PrepareAsync(modelsRoot, directory, audioTask, body, requestPath, Emit, token);
        if (sample is not null) sourcePath = sample.Latent;
        await using (var file = new FileStream(requestPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            await JsonSerializer.SerializeAsync(file, body, cancellationToken: token);
            file.Flush(true);
        }

        var runtime = MusicFlashRuntime.DirectoryPath;
        var info = new ProcessStartInfo(Path.Combine(runtime, MusicFlashRuntime.Executable))
        {
            WorkingDirectory = runtime, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8
        };
        MusicHardwareProbe.CleanEnvironment(info);
        void FileArg(string name, string path) { info.ArgumentList.Add(name); info.ArgumentList.Add(NativePath(path)); }
        FileArg("--lm", Path.Combine(directory, MusicFlashCatalog.LmFile));
        FileArg("--dit", Path.Combine(directory, MusicFlashCatalog.DitFile));
        FileArg("--decoder", Path.Combine(directory, MusicFlashCatalog.DecoderFile));
        FileArg("--request", requestPath);
        info.ArgumentList.Add("--auto-placement");
        info.ArgumentList.Add("--require-gpu");
        var preview = !scoreOnly && Preview is not null;
        if (scoreOnly)
        {
            info.ArgumentList.Add("--score-only");
            FileArg("--score", output);
        }
        else
        {
            FileArg("--out", output);
            FileArg("--latent", latent);
            if (sourcePath is not null) FileArg("--source", sourcePath);
            if (preview) info.ArgumentList.Add("--preview-pcm");
        }
        Emit(scoreOnly ? "[Flash] ABC" : "[Flash] BF16");
        await ExecuteAsync(info, token, sample?.Frames ?? 0, scoreOnly);
        if (scoreOnly)
        {
            var score = await File.ReadAllTextAsync(output, token);
            if (string.IsNullOrWhiteSpace(score)) throw new InvalidDataException("Missing Flash score.");
            body["score"] = score;
            LastRequestReceipt = body.ToJsonString();
        }
        else
        {
            var settings = await MusicFlashRequest.ReadReplayAsync(replay, token);
            if (sample is not null) await sample.RemoveSampleAsync(output, latent, replay, settings, token);
            if (audioTask?.Mode == MusicAudioTaskMode.Cover &&
                body["score"]!.GetValue<string>().Trim() != settings["score"]?.GetValue<string>().Trim())
                throw new InvalidDataException("Music.Transform.InvalidScore");
            var seconds = MusicWaveFile.ReadDuration(output).TotalSeconds;
            var bytes = new FileInfo(latent).Length;
            if (bytes <= 0 || bytes % (128 * sizeof(float)) != 0 || seconds <= 0)
                throw new InvalidDataException("Incomplete Flash audio or latents.");
            var savedSound = !resing && body.ContainsKey("music_tokens");
            if (savedSound) MusicFlashRequest.VerifySound(body, settings);
            if (resing || savedSound)
            {
                var frames = settings["music_tokens"]!.GetValue<string>().Count(c => c == ',') + 1;
                if (bytes != (long)frames * MusicFlashResingRecipe.BytesPerFrame ||
                    Math.Abs(seconds - frames / (double)MusicFlashResingRecipe.FramesPerSecond) > 0.0001)
                    throw new InvalidDataException(savedSound ? "Music.Flash.SoundMismatch" : "Music.Resing.ClockMismatch");
            }
            settings.Remove("music_tokens");
            settings.Remove("source_tokens");
            LastRequestReceipt = settings.ToJsonString();
            File.Move(replay, savedReplay);
            if (preview) Preview?.Invoke([], seconds, true);
        }
        LastRuntimePack = MusicFlashCatalog.RuntimeRevision;
    }

    private async Task ExecuteAsync(ProcessStartInfo info, CancellationToken token, int sampleFrames, bool scoreOnly)
    {
        using var process = await ApplicationInspector.StartWorkerAsync(info, "Music.Flash", token, "acemusic.cpp",
            model: MusicFlashCatalog.Variation);
        var tail = new StringBuilder();
        var usage = false;
        var errors = ReadDiagnosticsAsync();
        var audio = ReadPreviewAsync(process.StandardOutput.BaseStream, sampleFrames);
        var exit = process.WaitForExitAsync(token);
        try
        {
            // A malformed frame must unblock the writer even if the native pipe is full.
            var first = await Task.WhenAny(audio, errors, exit);
            await first;
            if (first != exit)
            {
                var next = await Task.WhenAny(first == audio ? errors : audio, exit);
                await next;
            }
            await exit;
            await Task.WhenAll(audio, errors);
            token.ThrowIfCancellationRequested();
            var code = MusicWorkerExit.Read(process, "Music.Flash");
            if (MusicFlashGpu.Rejection(code, scoreOnly, usage) is { } rejection)
                throw rejection;
            if (code != 0)
                throw new InvalidOperationException($"ACE Music Flash exit {code}: {tail}");
            ApplicationInspector.WorkerFinished(process);
        }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("music_worker_failed", "Music.Flash", process.Id,
                $"error={error.GetType().Name} stdout={audio.Status} stderr={errors.Status} exit={exit.Status}");
            await ApplicationInspector.WorkerFailedAsync(process, error, token, errors.IsCompletedSuccessfully ? tail.ToString() : null);
            throw;
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            try { await Task.WhenAll(audio, errors); }
            catch (Exception) when (token.IsCancellationRequested) { }
        }

        async Task ReadDiagnosticsAsync()
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                if (line.StartsWith("Usage:", StringComparison.Ordinal)) usage = true;
                if (line.StartsWith("[Flash] device=", StringComparison.Ordinal))
                    LastHardware = line["[Flash] device=".Length..];
                tail.AppendLine(line);
                if (tail.Length > 4096) tail.Remove(0, tail.Length - 4096);
                if (line.StartsWith("[Flash]") || line.StartsWith("[LM]") || line.StartsWith("[Pipeline]") ||
                    line.StartsWith("[Render]") || line.Contains("FATAL") ||
                    (line.StartsWith("[Load] ", StringComparison.Ordinal) && line.Contains(" backend: "))) Emit(line);
            }
        }
    }

    internal async Task ReadPreviewAsync(Stream stream, int sampleFrames = 0)
    {
        var remaining = sampleFrames * (48000 / MusicFlashResingRecipe.FramesPerSecond);
        var played = 0;
        var header = new byte[12];
        while (await stream.ReadAsync(header.AsMemory(0, 1)) != 0)
        {
            await stream.ReadExactlyAsync(header.AsMemory(1));
            var frames = BinaryPrimitives.ReadInt32LittleEndian(header);
            var seconds = BinaryPrimitives.ReadDoubleLittleEndian(header.AsSpan(4));
            if (frames is <= 0 or > 4096 || !double.IsFinite(seconds) || seconds is < 0 or > 600)
                throw new InvalidDataException("Invalid Flash audio header.");
            var samples = new byte[frames * 4];
            await stream.ReadExactlyAsync(samples);
            if (sampleFrames > 0)
            {
                var skip = Math.Min(frames, remaining);
                remaining -= skip;
                if (skip == frames) continue;
                if (skip > 0) samples = samples[(skip * 4)..];
                MusicFlashRecording.FadeStart(samples, played);
                played += samples.Length / 4;
                seconds = Math.Max(0, seconds - sampleFrames / (double)MusicFlashResingRecipe.FramesPerSecond);
            }
            Preview?.Invoke(samples, seconds, false);
        }
    }

    private void Emit(string line)
    {
        try { Log?.Invoke(line); }
        catch (Exception error) { OwnedProcessRegistry.Log("music_log_callback_failed", "Music.Flash", detail: error.GetType().Name); }
    }
}
