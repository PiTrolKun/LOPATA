using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Lopata.PcInspector;

namespace AIHub.Services.VideoUpscale;

internal sealed class KandinskyFfv1IntegrityException(string message, Exception? inner = null) : IOException(message, inner);

internal static class KandinskyFfv1Verifier
{
    private const string Operation = "Deno.Ffv1Verify";
    private const long GiB = 1L << 30;

    internal static async Task<UpscalePart> CheckAsync(FileStream file, long frames, (int Width, int Height)? size,
        bool stock, string stage, Action<string> log, CancellationToken token)
    {
        var clock = Stopwatch.StartNew();
        var threads = stock ? null : await ChooseThreadsAsync(token);
        try
        {
            var result = await ProbeAsync(file, frames, size, threads, token);
            Report(log, stage, clock, threads, "verified");
            return result;
        }
        catch (Exception error) when (threads is not null && CanRetryWithStock(error))
        {
            token.ThrowIfCancellationRequested();
            Report(log, stage, clock, threads, "decoder-launch-failed", error.Message);
        }
        catch (KandinskyFfv1IntegrityException error)
        {
            Report(log, stage, clock, threads, "integrity-error", error.Message);
            throw;
        }

        clock.Restart();
        try
        {
            var result = await ProbeAsync(file, frames, size, null, token);
            Report(log, stage, clock, null, "verified-after-fallback");
            return result;
        }
        catch (KandinskyFfv1IntegrityException error)
        {
            Report(log, stage, clock, null, "integrity-error", error.Message);
            throw;
        }
    }

    internal static async Task<UpscalePart> ProbeAsync(FileStream file, long frames, (int Width, int Height)? size,
        int? threads, CancellationToken token)
    {
        string[] threadOptions = threads is { } count ? ["-threads", count.ToString(CultureInfo.InvariantCulture)] : [];
        var (exit, output, error) = await UpscaleFfmpeg.ExecuteAsync(true,
            ["-v", "error", .. threadOptions, "-err_detect", "crccheck+bitstream+buffer+explode", "-count_frames", "-select_streams", "v:0",
                "-show_entries", "stream=codec_name,width,height,nb_read_frames", "-of", "json", file.Name], token, Operation);
        if (exit != 0 && threads is not null && IsThreadOptionError(error))
            throw new UnsupportedThreadOptionException(error.Trim());
        if (exit is not (0 or 1))
            throw VideoGenerationWorkerCrashException.FromExit(exit, Operation + ": " + error.Trim());
        if (exit != 0 || !string.IsNullOrWhiteSpace(error))
            throw new KandinskyFfv1IntegrityException($"FFprobe exit={exit}: {error.Trim()}");

        (int Width, int Height) dimensions;
        try
        {
            using var document = JsonDocument.Parse(output);
            var video = document.RootElement.GetProperty("streams").EnumerateArray().Single();
            dimensions = (video.GetProperty("width").GetInt32(), video.GetProperty("height").GetInt32());
            if (video.GetProperty("codec_name").GetString() != "ffv1" || dimensions.Width <= 0 || dimensions.Height <= 0
                || size is { } expected && dimensions != expected
                || !long.TryParse(video.GetProperty("nb_read_frames").GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var decoded)
                || decoded != frames)
                throw new KandinskyFfv1IntegrityException("FFV1 codec, dimensions or decoded frame count differ.");
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new KandinskyFfv1IntegrityException("FFprobe did not report a complete FFV1 stream.", exception);
        }
        return new(file.Name, await HashAsync(file, token), frames, dimensions.Width, dimensions.Height);
    }

    internal static async Task<string> HashAsync(FileStream file, CancellationToken token)
    {
        file.Position = 0;
        return Convert.ToHexString(await SHA256.HashDataAsync(file, token));
    }

    internal static int SelectThreads(int processors, double? cpuPercent, long? availableRam)
    {
        var availableCpu = processors * (100 - (cpuPercent ?? 100)) / 100;
        if (availableCpu >= 4 && availableRam is >= 4 * GiB) return 4;
        if (availableCpu >= 2 && availableRam is >= 2 * GiB) return 2;
        return 1;
    }

    private static async Task<int?> ChooseThreadsAsync(CancellationToken token)
    {
        var (cpu, ram) = await WindowsInspectorTelemetry.ReadCpuAndMemoryAsync(token);
        return SelectThreads(Environment.ProcessorCount, cpu, ram);
    }

    private static bool CanRetryWithStock(Exception error) => error is Win32Exception or UnsupportedThreadOptionException;

    private static bool IsThreadOptionError(string error) => error.Contains("threads", StringComparison.OrdinalIgnoreCase)
        && (error.Contains("option not found", StringComparison.OrdinalIgnoreCase)
            || error.Contains("unrecognized option", StringComparison.OrdinalIgnoreCase)
            || error.Contains("error setting option", StringComparison.OrdinalIgnoreCase));

    internal static void Report(Action<string> log, string stage, Stopwatch elapsed, int? threads, string outcome, string? detail = null) =>
        log(FormattableString.Invariant($"FFV1 · {stage} · threads={threads?.ToString(CultureInfo.InvariantCulture) ?? "stock"} · {elapsed.Elapsed.TotalSeconds:F3} s · {outcome}")
            + (detail is null ? "" : " · " + detail));

    private sealed class UnsupportedThreadOptionException(string message) : IOException(message);
}
