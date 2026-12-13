using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;

namespace AIHub.Services;

public static class MusicSourceLyrics
{
    public static readonly string[] Components = ["runtime.whisper.cpu", "model.whisper.small"];
    public static async Task PrepareAsync(bool download, IProgress<AIHub.Models.ComponentDownloadProgress>? progress, CancellationToken token)
    {
        await ComponentLicenseGate.EnsureAsync(["basic"], token); var manager = new ComponentManager();
        foreach (var id in Components) {
            if (download) await manager.DownloadAndInstallAsync(id, progress, token);
            try { _ = InstalledComponentArtifact.Resolve(manager.Verify(id)); }
            catch (IOException error) { throw new InvalidDataException("Music.Transform.RecognizerMissing", error); }
        }
        await MusicAudioRuntime.Default.PrepareAsync(token);
    }
    public static async Task<string> ReadEmbeddedAsync(string source, CancellationToken token)
    {
        await MusicAudioRuntime.Default.PrepareAsync(token);
        using var data = JsonDocument.Parse(await MusicAudioRuntime.Default.RunAsync(true,
            ["-v", "error", "-show_entries", "format=format_name,duration:format_tags", "-of", "json", source], token));
        if (!data.RootElement.TryGetProperty("format", out var format)) return "";
        if (format.TryGetProperty("tags", out var tags))
            foreach (var tag in tags.EnumerateObject())
                if (tag.Name.Equals("lyrics", StringComparison.OrdinalIgnoreCase) || tag.Name.StartsWith("unsyncedlyrics", StringComparison.OrdinalIgnoreCase))
                    return tag.Value.GetString() ?? "";
        return MusicRuachTake.ReadLyrics(source, format);
    }
    public static async Task<string> RecognizeAsync(string source, CancellationToken token, double start = 0, double? end = null)
    {
        await PrepareAsync(false, null, token);
        var folder = Path.Combine(AppDataPaths.BaseDirectory, "Music", "Transcriptions", Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var wave = Path.Combine(folder, "audio.wav"); var output = Path.Combine(folder, "words");
        await MusicAudioRuntime.Default.RunAsync(false, ["-nostdin", "-v", "error", "-n", "-ss", start.ToString("R", System.Globalization.CultureInfo.InvariantCulture), "-i", source, "-t", Math.Min(360, end is { } finish ? finish - start : 360).ToString("R", System.Globalization.CultureInfo.InvariantCulture), "-map", "0:a:0", "-map_metadata", "-1", "-c:a", "pcm_s16le", "-ar", "16000", "-ac", "1", "-f", "wav", wave], token);
        try { return await TranscribeAsync(wave, output, null, token); }
        finally { if (File.Exists(wave)) File.Delete(wave); }
    }

    // Both callers supply an owned mono 16 kHz wave and a unique output prefix.
    internal static async Task<string> TranscribeAsync(string wave, string output, string? timingLanguage, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var manager = new ComponentManager();
        string Artifact(string id) => InstalledComponentArtifact.Resolve(manager.Verify(id));
        var timed = timingLanguage is not null;
        var file = output + (timed ? ".json" : ".txt");
        var info = new ProcessStartInfo(Artifact(Components[0])) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        MusicHardwareProbe.CleanEnvironment(info);
        foreach (var argument in new[] { "-m", Artifact(Components[1]), "-f", wave, timed ? "-ojf" : "-otxt", "-of", output, "-l", timingLanguage ?? "auto", "-ng", "-t", Math.Clamp(Environment.ProcessorCount / 2, 1, 8).ToString() }) info.ArgumentList.Add(argument);
        using var process = OwnedProcessRegistry.Shared.Start(info, timed ? "Music.LyricsAlignment.Whisper" : "Music.Cover.Lyrics");
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromMinutes(30));
        try {
            await process.WaitForExitAsync(timeout.Token); await Task.WhenAll(stdout, stderr);
            if (process.ExitCode != 0 || !File.Exists(file) || (timed && new FileInfo(file).Length is <= 0 or > 16_777_216))
                throw new IOException("Music.Transform.RecognitionFailed");
            return await File.ReadAllTextAsync(file, token);
        } catch (OperationCanceledException) when (timed && !token.IsCancellationRequested) {
            throw new IOException("Music.Transform.RecognitionFailed");
        } finally {
            if (!process.HasExited) process.Kill(true);
            await process.WaitForExitAsync(CancellationToken.None); await Task.WhenAll(stdout, stderr);
        }
    }
}
