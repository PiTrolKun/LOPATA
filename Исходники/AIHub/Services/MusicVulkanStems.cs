using System.ComponentModel;
using System.IO;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>Optional Flash separation. No changes to the synthesizer or to the ONNX profile.</summary>
internal sealed class MusicVulkanStems : IMusicStemsWorker
{
    internal static bool DeviceFailure(Exception error) => error is IOException or InvalidDataException or
        Win32Exception or TimeoutException or JsonException or KeyNotFoundException or FormatException or BadImageFormatException;

    public async Task<MusicStemReceipt> SeparateAsync(string source, string sourceHash, string folder,
        Action<string> log, CancellationToken token)
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(log);
        await MusicOutputPublisher.MatchHashAsync(source, sourceHash, token);
        var duration = MusicWaveFile.ReadDuration(source);
        var audio = MusicAudioRuntime.Default;
        await audio.PrepareAsync(token);
        SafeUpdatePath.RejectLinks(folder);
        Directory.CreateDirectory(folder);
        var scratch = Path.GetFullPath(folder).Length > 168
            ? Directory.CreateTempSubdirectory("Lopata-Sep-").FullName
            : MusicResingWork.NewStage(folder, "separator");
        var input = Path.Combine(scratch, "input.wav");
        var stems = Path.Combine(scratch, "tracks");
        try
        {
            SafeUpdatePath.RejectLinks(scratch);
            Directory.CreateDirectory(stems);
            await MusicSeparationRuntime.PrepareAsync(false, null, token);
            var device = await VulkanSeparatorProcess.ProbeAsync(log, token);
            await audio.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-i", source, "-map", "0:a:0", "-ar",
                "44100", "-ac", "2", "-c:a", "pcm_s16le", "-bitexact", "-f", "wav", input], token);
            var frames = (new FileInfo(input).Length - 44) / 4;
            if (Math.Abs(frames - duration.TotalSeconds * 44100) > 2)
                throw new InvalidDataException("Music.Resing.ClockMismatch");
            await VulkanSeparatorProcess.SeparateAsync(device, scratch, duration.TotalSeconds, log, token);
            string[] mixed = [Path.Combine(scratch, "voice.wav"), Path.Combine(scratch, "music.wav")];
            var gain = await Task.Run(() => MusicSixStemMix.Write(stems, frames, mixed[0], mixed[1], token), token);
            var final = new[] { Path.Combine(folder, "voice.wav"), Path.Combine(folder, "music.wav") };
            for (var i = 0; i < 2; i++)
            {
                await audio.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-i", mixed[i], "-ar", "48000", "-ac", "2", "-c:a", "pcm_s16le", "-f", "wav", final[i]], token);
                MusicPcm16.MatchLength(final[i], (long)Math.Round(duration.TotalSeconds * 48000));
            }
            return new MusicStemReceipt(final[0], final[1], await MusicOutputPublisher.HashAsync(final[0], token),
                await MusicOutputPublisher.HashAsync(final[1], token), sourceHash, MusicSeparationRuntime.Provider, device, gain)
            {
                ModelRevision = MusicSeparationRuntime.ModelRevision, ModelHash = MusicSeparationRuntime.ModelHash,
                Runtime = MusicSeparationRuntime.Runtime
            };
        }
        finally
        {
            try { SafeUpdatePath.RejectLinks(scratch); Directory.Delete(scratch, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { log("[Stems] Cannot clean a private temporary directory: " + ex.Message); }
        }
    }
}

/// <summary>Use the known local ONNX path when a driver fails or free memory changes after preparation.</summary>
internal sealed class MusicFlashStems(IMusicStemsWorker? fast = null, IMusicStemsWorker? classic = null) : IMusicStemsWorker
{
    public async Task<MusicStemReceipt> SeparateAsync(string source, string sourceHash, string folder,
        Action<string> log, CancellationToken token)
    {
        try
        {
            return await (fast ?? new MusicVulkanStems()).SeparateAsync(source, sourceHash, folder, log, token);
        }
        catch (Exception ex) when (MusicVulkanStems.DeviceFailure(ex))
        {
            token.ThrowIfCancellationRequested();
            log($"[Stems] Vulkan path unavailable ({ex.Message}). Trying the verified ONNX profile.");
            if (classic is null && !File.Exists(MusicStemsCatalog.ModelPath(new ComponentManager())))
                throw new IOException("Music.Resing.SeparationGpu", ex);
            return await (classic ?? new MusicStemsWorker()).SeparateAsync(source, sourceHash,
                MusicResingWork.NewStage(folder, "onnx"), log, token);
        }
    }
}
