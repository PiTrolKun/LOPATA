using System.IO;
using System.Text;
using AIHub.Models;

namespace AIHub.Services;

public static class MusicStemFolder
{
    public static async Task CopyAsync(string source, string destinationParent, CancellationToken token,
        IReadOnlyDictionary<string, MusicTimedLyrics>? timedTracks = null)
    {
        source = Path.GetFullPath(source); destinationParent = Path.GetFullPath(destinationParent);
        var target = Path.Combine(destinationParent, Path.GetFileName(source));
        if (target.Equals(source, StringComparison.OrdinalIgnoreCase) && Directory.Exists(source)) return;
        if (Directory.Exists(target) || File.Exists(target) || destinationParent.Equals(source, StringComparison.OrdinalIgnoreCase)
            || destinationParent.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("A song folder already exists or the destination is inside the source.");
        if ((File.GetAttributes(source) & FileAttributes.ReparsePoint) != 0 || Directory.GetDirectories(source).Length != 0)
            throw new IOException("Unexpected linked or nested song bundle.");
        var files = Directory.GetFiles(source);
        if (files.Any(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0 || p.EndsWith(".partial", StringComparison.OrdinalIgnoreCase)))
            throw new IOException("The song bundle is not ready for copying.");
        var stage = Path.Combine(destinationParent, ".lopata-song-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            foreach (var path in files)
            {
                var name = Path.GetFileName(path);
                var outputPath = Path.Combine(stage, name);
                if (timedTracks?.TryGetValue(path, out var timing) == true && timing.Performance is not null)
                    await MusicLyricsTimingMetadata.WriteCopyAsync(path, outputPath, timing, token);
                else if (name == "song.txt" && timedTracks?.Values.FirstOrDefault(value => value.Performance is not null) is { } textTiming)
                {
                    var original = await File.ReadAllTextAsync(path, token);
                    var heading = original.LastIndexOf("\n" + MusicStemPublisher.TimingHeading, StringComparison.Ordinal);
                    var report = new StringBuilder(heading < 0 ? original : original[..heading]);
                    report.AppendLine().AppendLine(MusicStemPublisher.TimingHeading);
                    report.AppendLine(textTiming.Provider + " " + textTiming.ProviderVersion + "; payload=" + textTiming.AudioPayloadHash);
                    MusicStemPublisher.AppendPerformance(report, textTiming.Performance!);
                    await using var output = new StreamWriter(new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None));
                    await output.WriteAsync(report.ToString().AsMemory(), token);
                }
                else
                {
                    await using var input = File.OpenRead(path);
                    await using var output = new FileStream(outputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    await input.CopyToAsync(output, token);
                    await output.FlushAsync(token);
                }
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                foreach (var path in files) File.Delete(Path.Combine(stage, Path.GetFileName(path)));
                Directory.Delete(stage);
            }
        }
    }
}
