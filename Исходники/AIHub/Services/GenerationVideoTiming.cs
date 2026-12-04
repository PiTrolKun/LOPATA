using System.IO;
namespace AIHub.Services;

internal static class GenerationVideoTiming
{
    /// <summary>Stamp the finished staging file without decoding its video, audio or subtitle tracks.</summary>
    internal static async Task StampAsync(string path, OutputProvenance facts, string kind, string tag,
        Func<IReadOnlyList<string>, CancellationToken, Task> remux, CancellationToken token)
    {
        if (GenerationHistory.MeasurePublication(kind) is not { } seconds) return;
        var extension = Path.GetExtension(path);
        var output = Path.Combine(Path.GetDirectoryName(path)!, ".lopata-time-" + Guid.NewGuid().ToString("N") + extension);
        var stamped = facts with { GenerationSeconds = seconds };
        using var capacity = ManagedWorkStorage.Current.Reserve(Path.GetDirectoryName(path)!, new FileInfo(path).Length);
        try
        {
            var args = new List<string> { "-nostdin", "-v", "error", "-n", "-i", path, "-map", "0", "-map_metadata", "0",
                "-map_chapters", "0", "-c", "copy", "-metadata", tag + "=" + stamped.Json() };
            if (extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase)) args.AddRange(["-movflags", "+faststart+use_metadata_tags"]);
            args.Add(output);
            await remux(args, token);
            token.ThrowIfCancellationRequested();
            File.Move(output, path, overwrite: true);
        }
        finally { File.Delete(output); }
    }
}
