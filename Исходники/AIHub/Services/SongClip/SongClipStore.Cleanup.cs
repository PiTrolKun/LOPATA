using System.IO;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipStore
{
    internal bool ReleasePublished(string id, SongClipResult result)
    {
        if (family != "SongClip/Projects" || !Guid.TryParseExact(result.Id, "N", out _))
            return false;
        var relativeAttempt = $"attempts/{result.Id}";
        if (result.File != $"results/{result.Id}.mp4" && result.File != $"{relativeAttempt}/clip.mp4")
            return false;

        try
        {
            var project = Load(id);
            if (string.Equals(project.PendingAttemptId, result.Id, StringComparison.OrdinalIgnoreCase)
                || !project.Results.Any(saved => saved.Id == result.Id && saved.File == result.File)
                || project.Results.Any(saved => saved.File != result.File && saved.File.Replace('\\', '/')
                    .StartsWith(relativeAttempt + "/", StringComparison.OrdinalIgnoreCase)))
                return false;

            var work = Resolve(id, relativeAttempt);
            if (!string.Equals(Path.GetFileName(work), result.Id, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFileName(Path.GetDirectoryName(work)), "attempts", StringComparison.OrdinalIgnoreCase))
                return false;

            // The editor still reads the confirmed song timings from the saved attempt.
            var snapshotPath = Path.Combine(work, "snapshot.json");
            SafeUpdatePath.RejectLinks(snapshotPath);
            if (!File.Exists(snapshotPath)
                || JsonSerializer.Deserialize<SongClipAttempt>(File.ReadAllText(snapshotPath)) is not { } snapshot
                || snapshot.Id != result.Id || snapshot.ProjectId != id)
                return false;

            var clipPath = Resolve(id, result.File);
            SafeUpdatePath.RejectLinks(clipPath);
            using var clip = File.OpenRead(clipPath);
            if (clip.Length == 0) return false;

            foreach (var entry in new DirectoryInfo(work).EnumerateFileSystemInfos())
            {
                if (string.Equals(entry.FullName, snapshotPath, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(entry.FullName, clipPath, StringComparison.OrdinalIgnoreCase))
                    continue;
                DeleteIntermediate(entry);
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            OwnedProcessRegistry.Log("song_clip_cleanup_pending", "SongClip", detail: error.Message);
            return false;
        }
    }

    private static void DeleteIntermediate(FileSystemInfo entry)
    {
        SafeUpdatePath.RejectLinks(entry.FullName);
        if (entry is DirectoryInfo directory)
            foreach (var child in directory.EnumerateFileSystemInfos())
                DeleteIntermediate(child);
        entry.Delete();
    }
}
