using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services;

internal static partial class RetiredMusicAceCleanup
{
    // These are XL-specific extracted files. Never trust a local Python inventory, enumerate a
    // cache recursively, or remove a directory, the packaged engine, shared Python, or Torch.
    private static async Task<(long Bytes, int Preserved, bool Complete)> RemoveCachesAsync(
        ManagedModelLibraryStore store, string appData, Func<bool> busy, CancellationToken token)
    {
        long removed = 0;
        var preserved = 0;
        var python = SafeUpdatePath.Resolve(appData, "Music/Python/" + MusicAceCatalog.RuntimeRevision);
        if (Directory.Exists(python) && !SharedDirectory(store, python, null))
        {
            await using var input = typeof(MusicAceRuntime).Assembly.GetManifestResourceStream("AIHub.AcePythonManifest")
                ?? throw new InvalidDataException("Missing pinned ACE overlay manifest.");
            using var manifest = await JsonDocument.ParseAsync(input, cancellationToken: token);
            var files = manifest.RootElement.GetProperty("files").EnumerateArray().Select(row =>
                (row.GetProperty("path").GetString()!, row.GetProperty("sha256").GetString()!));
            if (!await RemoveAsync(python, files)) return (removed, preserved, false);
        }

        var source = SafeUpdatePath.Resolve(appData, "Music/AceSource/" + MusicAceCatalog.SourceRevision);
        if (File.Exists(Path.Combine(source, "manifest.json")) && !SharedDirectory(store, source, null))
        {
            IReadOnlyDictionary<string, string> pinned;
            try { pinned = await MusicAceSource.ReadPinnedFilesAsync(source, token); }
            catch (InvalidDataException) { return (removed, preserved + 1, true); }
            // Keep the pinned inventory until all other files are processed so a retry can resume.
            var files = pinned.Select(item => (item.Key, item.Value)).Append(("manifest.json", MusicAceSource.ManifestDigest));
            if (!await RemoveAsync(source, files)) return (removed, preserved, false);
        }
        return (removed, preserved, true);

        async Task<bool> RemoveAsync(string root, IEnumerable<(string Relative, string Sha)> files)
        {
            var invalidated = false;
            foreach (var (relative, sha) in files)
            {
                token.ThrowIfCancellationRequested();
                // Both manifests above are pinned. A resumed cleanup can have thousands of
                // missing entries. Only walk and validate the ancestors of existing candidates.
                if (!File.Exists(Path.Combine(root, relative))) continue;
                var path = RuntimeFileAudit.Contained(root, relative);
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                var size = info.Length;
                var write = info.LastWriteTimeUtc;
                await using (var stream = File.OpenRead(path))
                {
                    if (!Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).Equals(sha, StringComparison.OrdinalIgnoreCase))
                    {
                        preserved++;
                        continue;
                    }
                }
                token.ThrowIfCancellationRequested();
                if (busy()) return false;
                if (!invalidated) { ComponentAudit.Invalidate(root); invalidated = true; }
                SafeUpdatePath.RejectLinks(path);
                info.Refresh();
                if (!info.Exists || info.Length != size || info.LastWriteTimeUtc != write) return false;
                File.Delete(path);
                removed += size;
            }
            return true;
        }
    }
}
