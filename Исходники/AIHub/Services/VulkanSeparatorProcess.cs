using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AIHub.Services;

/// <summary>Short-lived offline CLI only. No HTTP service, port, model lookup or server state.</summary>
internal static class VulkanSeparatorProcess
{
    internal static bool IsVulkanName(string? name) =>
        name is { Length: > 6 and < 13 } && name.StartsWith("Vulkan", StringComparison.Ordinal) &&
        name.AsSpan(6).IndexOfAnyExceptInRange('0', '9') < 0;

    internal static string? SelectDevice(string report)
    {
        try
        {
            using var doc = JsonDocument.Parse(report);
            return Choose(doc.RootElement);
        }
        catch (Exception ex) when (ex is InvalidOperationException or JsonException or KeyNotFoundException or FormatException)
        {
            return null;
        }
    }

    private static string? Choose(JsonElement root)
    {
        string? selected = null;
        long best = -1;
        if (root.GetProperty("schema_version").GetInt32() != 1) return null;
        foreach (var device in root.GetProperty("devices").EnumerateArray())
        {
            if (device.GetProperty("backend").GetString() != "vulkan" ||
                device.GetProperty("type").GetString() is not ("gpu" or "igpu")) continue;
            var name = device.GetProperty("name").GetString();
            if (!IsVulkanName(name)) continue;
            var memory = device.GetProperty("memory");
            var free = memory.GetProperty("free_bytes").GetInt64();
            if (free > best && free >= 768L * 1024 * 1024)
            {
                selected = name;
                best = free;
            }
        }
        return selected;
    }

    internal static async Task<string> ProbeAsync(Action<string> log, CancellationToken token)
    {
        var info = await RunAsync(["--list-devices", "--json"], TimeSpan.FromSeconds(25), log, token);
        var selected = SelectDevice(info) ?? throw new IOException("Music.Resing.SeparationGpu");
        log("[Stems] HT-Demucs 6s / F16 · " + selected);
        return selected;
    }

    internal static async Task SeparateAsync(string device, string scratch, double seconds,
        Action<string> log, CancellationToken token)
    {
        if (!IsVulkanName(device)) throw new InvalidDataException("Music.Resing.SeparationGpu");
        // The native file writer appends a temporary suffix and still uses narrow MAX_PATH
        // paths. Keep user-supplied names and deep job paths out of its arguments.
        string model = MusicSeparationRuntime.ModelPath;
        if (model.Length > 240 || model.Any(c => !char.IsAscii(c)))
        {
            var local = Path.Combine(scratch, "model.gguf");
            File.Copy(model, local, overwrite: false);
            await MusicOutputPublisher.MatchHashAsync(local, MusicSeparationRuntime.ModelHash, token);
            model = "model.gguf";
        }
        var report = await RunAsync(["--task", "sep", "--family", MusicSeparationRuntime.Family,
            "--model", model, "--backend", "vulkan", "--device-name", device,
            "--audio", "input.wav", "--out-dir", "tracks", "--out-format", "float32"],
            TimeSpan.FromMinutes(Math.Clamp(seconds / 3, 5, 120)), log, token, scratch);
        var lines = report.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (!lines.Contains("family=" + MusicSeparationRuntime.Family) || !lines.Contains("task=sep") ||
            !lines.Contains("mode=offline")) throw new InvalidDataException("Music.Resing.SeparationOutput");
    }

    private static async Task<string> RunAsync(string[] args, TimeSpan timeout, Action<string> log, CancellationToken token,
        string? workingDirectory = null)
    {
        token.ThrowIfCancellationRequested();
        var directory = MusicSeparationRuntime.DirectoryPath;
        var info = new ProcessStartInfo(Path.Combine(directory, MusicSeparationRuntime.Executable))
        {
            CreateNoWindow = true, UseShellExecute = false, WorkingDirectory = workingDirectory ?? directory,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        cancellation.CancelAfter(timeout);
        using var child = OwnedProcessRegistry.Shared.Start(info, "Music.Separation.Vulkan");
        var output = DrainAsync(child.StandardOutput);
        var errors = DrainAsync(child.StandardError);
        try { await child.WaitForExitAsync(cancellation.Token); }
        catch (OperationCanceledException)
        {
            await OwnedProcessRegistry.Shared.StopAndWaitAsync(child.Id);
            await Task.WhenAll(output, errors);
            token.ThrowIfCancellationRequested();
            throw new TimeoutException("Music.Resing.SeparationGpu");
        }
        var stdout = await output;
        var stderr = await errors;
        token.ThrowIfCancellationRequested();
        if (child.ExitCode != 0)
        {
            log($"[Stems] Vulkan worker exited {child.ExitCode}. {stderr.Trim()} {stdout.Trim()}");
            throw new IOException("Music.Resing.SeparationGpu");
        }
        return stdout;
    }

    private static async Task<string> DrainAsync(StreamReader stream)
    {
        var buffer = new char[2048];
        var result = new StringBuilder();
        while (await stream.ReadAsync(buffer.AsMemory()) is var count && count != 0)
        {
            const int limit = 64 * 1024;
            if (result.Length < limit) result.Append(buffer, 0, Math.Min(count, limit - result.Length));
        }
        return result.ToString();
    }
}
