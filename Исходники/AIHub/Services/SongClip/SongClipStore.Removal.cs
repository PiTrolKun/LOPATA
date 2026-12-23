using System.IO;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipStore
{
    internal sealed record OwnedFile(string Path, long Bytes, DateTime Modified);
    internal sealed record Footprint(string ProjectId, OwnedFile[] Files, string[] Folders, bool CanRemove)
    {
        internal long Bytes => Files.Sum(f => f.Bytes);
    }

    internal Footprint Measure(SongClipProject project, LibraryIndex index, CancellationToken token)
    {
        if (family != "SongClip/Projects") throw new InvalidDataException();
        var home = Path.GetFullPath(Folder(project.Id));
        SafeUpdatePath.RejectLinks(home);
        if (!Path.GetFileName(home).Equals(project.Id, StringComparison.OrdinalIgnoreCase)
            || directory is null && !home.EndsWith(Path.Combine("SongClip", "Projects", project.Id), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        var files = new List<OwnedFile>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = project.Results.Where(r => Guid.TryParseExact(r.Id, "N", out _) && r.File == $"results/{r.Id}.mp4")
            .Select(r => r.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool safe = index.Complete;
        Walk(home, false);
        foreach (var attempt in index.Attempts[project.Id])
        {
            if (!attempt.Path.EndsWith(Path.Combine("SongClip", "Attempts", attempt.Id), StringComparison.OrdinalIgnoreCase))
            { safe = false; continue; }
            Walk(attempt.Path, true);
        }
        return new(project.Id, files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase).ToArray(),
            folders.OrderByDescending(x => x.Length).ToArray(), safe);

        void Walk(string root, bool work)
        {
            token.ThrowIfCancellationRequested();
            SafeUpdatePath.RejectLinks(root);
            if (!folders.Add(root)) return;
            foreach (var item in new DirectoryInfo(root).EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint)) { safe = false; continue; }
                var relative = Path.GetRelativePath(home, item.FullName).Replace('\\', '/');
                var top = relative.Split('/', 2)[0];
                if (item is DirectoryInfo)
                {
                    if (work || top is "screenwriter" or "direction" or "direction-cards" ||
                        relative is "attachments" or "sources" or "results" or "attempts")
                        Walk(item.FullName, work);
                    else if (top == "attempts" && Guid.TryParseExact(item.Name, "N", out _)
                        && ReadAttempt(item.FullName, item.Name)?.ProjectId == project.Id) Walk(item.FullName, true);
                }
                else if (item is FileInfo file && !index.Shared.Contains(item.FullName)
                    && IsOwned(file, relative, top, results, work))
                    files.Add(new(file.FullName, file.Length, file.LastWriteTimeUtc));
            }
        }
    }

    private static bool IsOwned(FileInfo file, string relative, string top, HashSet<string> results, bool work)
    {
        if (relative == "project.json" || results.Contains(relative)) return true;
        var name = Path.GetFileNameWithoutExtension(file.Name);
        var ext = file.Extension.ToLowerInvariant();
        if (top is "sources" or "attachments")
            return name.Length == 64 && name.All(char.IsAsciiHexDigit) && (top == "attachments" || ext == ".json");
        if (work)
        {
            if (ext is ".json" or ".log" or ".jsonl" or ".nbi" or ".nbc" or ".lock" or ".safetensors") return true;
            var parent = file.Directory?.Name;
            if (ext == ".mp4") return name is "clip" or "clip.installing" or "motion-raw" or "motion-video"
                or "montage-raw" or "deno-finished" or "geek-raw" or "montage-video" or "joined.installing"
                or "scaled.installing" or "infinitetalk-output" or "infinitetalk-video.pending"
                || parent == "montage-clips" && name.Length == 6 && name.All(char.IsAsciiDigit)
                || parent == "clips" && Numbered("clip_") || parent == "render" && name == "output";
            if (ext == ".png") return parent switch
            {
                "infinite-frames" => Numbered("frame_"),
                "background" => Numbered("keyframe_"),
                "cards" => Numbered("card_"),
                "clips" => Numbered("handoff_"),
                "native-input" or "native-output" or "native-temp" or "rtx-kandinsky" => true,
                _ => false
            };
            return file.Name is "original.wav" or "analysis_mono.wav" or "enhanced.mkv";

            bool Numbered(string prefix) => name.StartsWith(prefix, StringComparison.Ordinal)
                && name.Length > prefix.Length && name[prefix.Length..].All(char.IsAsciiDigit);
        }
        return top is "screenwriter" or "direction" or "direction-cards"
            && ext is ".json" or ".jsonl" or ".log" or ".nbi" or ".nbc" or ".lock";
    }

    // Rebuild the allowlist after confirmation. Never recursively erase a
    // directory, and never trust a result path or an address by itself.
    internal void DeleteOwned(Footprint confirmed)
    {
        var id = confirmed.ProjectId;
        if (!confirmed.CanRemove || SongClipLibraryEntry.Operation(id) != null) throw new InvalidOperationException();
        var project = Load(id);
        var current = Measure(project, IndexLibrary(CancellationToken.None), CancellationToken.None);
        var document = Path.Combine(Folder(id), "project.json");
        if (!current.CanRemove || !current.Files.SequenceEqual(confirmed.Files)
            || !current.Files.Any(f => f.Path == document) || SongClipLibraryEntry.Describe(project).Protected
            || SongClipLibraryEntry.Operation(id) != null) throw new InvalidOperationException();
        foreach (var file in current.Files)
        {
            SafeUpdatePath.RejectLinks(file.Path);
            using var check = File.Open(file.Path, FileMode.Open, FileAccess.Read, FileShare.None);
            if (check.Length != file.Bytes || File.GetLastWriteTimeUtc(file.Path) != file.Modified
                || File.GetAttributes(file.Path).HasFlag(FileAttributes.ReadOnly)) throw new IOException();
        }
        foreach (var file in current.Files.OrderBy(f => f.Path == document))
        {
            SafeUpdatePath.RejectLinks(file.Path);
            if (File.GetLastWriteTimeUtc(file.Path) != file.Modified || SongClipLibraryEntry.Operation(id) != null)
                throw new IOException();
            File.Delete(file.Path);
        }
        foreach (var dir in current.Folders)
        {
            try
            {
                SafeUpdatePath.RejectLinks(dir);
                if (!Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir, false);
            }
            catch (Exception e) when (LibraryReadError(e)) { /* Unmanaged entries stay in place. */ }
        }
    }
}
