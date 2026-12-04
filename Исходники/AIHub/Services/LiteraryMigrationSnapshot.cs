using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services;

internal static class LiteraryMigrationSnapshot
{
    private static readonly string[] Roots = ["project.json", "chapters", "Materials", "Rag", "working-draft.txt"];
    private sealed record Entry(string RelativePath, long Length, string Sha256);
    private sealed record Inventory(string ProjectId, Entry[] Files);

    internal static async Task VerifyOrCreateAsync(LiteraryProjectLayout layout, CancellationToken token)
    {
        var backup = Path.Combine(layout.Root, "MigrationBackup-v1");
        SafeUpdatePath.RejectLinks(backup);
        Directory.CreateDirectory(backup);
        var inventoryPath = Path.Combine(backup, ".inventory.json");
        var completionPath = Path.Combine(backup, ".complete");
        var legacyPath = Path.Combine(backup, ".legacy-complete");
        foreach (var path in new[] { inventoryPath, completionPath, legacyPath }) SafeUpdatePath.RejectLinks(path);
        foreach (var staging in Directory.EnumerateFiles(backup, ".copy-*"))
        {
            if (!Guid.TryParseExact(Path.GetFileName(staging)[6..], "N", out _)) continue;
            SafeUpdatePath.RejectLinks(staging);
            TryDeleteStaging(staging);
        }

        if (File.Exists(inventoryPath) && File.Exists(completionPath))
        {
            var savedText = LiteraryChapterFiles.Read(inventoryPath);
            if (LiteraryChapterFiles.Read(completionPath) != Digest(savedText))
                throw new InvalidDataException("The literary migration backup completion record is invalid.");
            var saved = ReadInventory(savedText, layout.ProjectId);
            var backupFiles = await InspectAsync(backup, token);
            if (!saved.Files.SequenceEqual(backupFiles))
                throw new InvalidDataException("The completed literary migration backup no longer matches its file inventory.");
            return;
        }

        if (File.Exists(completionPath))
            File.Move(completionPath, legacyPath);
        var source = await InspectAsync(layout.Root, token);
        if (!source.Any(item => item.RelativePath == "project.json"))
            throw new InvalidDataException("The literary project metadata is missing.");
        var existing = await InspectAsync(backup, token);
        if (File.Exists(legacyPath) && !source.SequenceEqual(existing))
            throw new InvalidDataException("The legacy literary backup differs from the current project. Both copies were kept for review.");
        var current = new Inventory(layout.ProjectId, source);
        if (File.Exists(inventoryPath))
        {
            var pending = ReadInventory(LiteraryChapterFiles.Read(inventoryPath), layout.ProjectId);
            if (!source.SequenceEqual(pending.Files))
                throw new InvalidDataException("The literary project changed during backup. Both copies were kept for review.");
        }
        else LiteraryChapterFiles.Write(inventoryPath, JsonSerializer.Serialize(current));

        var prior = existing.ToDictionary(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase);
        if (prior.Keys.Except(source.Select(entry => entry.RelativePath), StringComparer.OrdinalIgnoreCase).Any())
            throw new InvalidDataException("The unfinished literary backup contains files missing from the project. Both copies were kept for review.");
        foreach (var entry in source)
        {
            token.ThrowIfCancellationRequested();
            if (prior.GetValueOrDefault(entry.RelativePath) == entry) continue;
            await CopyAsync(layout.Root, backup, entry, token);
        }

        layout.EnsurePresent();
        var savedFiles = await InspectAsync(backup, token);
        var currentFiles = await InspectAsync(layout.Root, token);
        if (!source.SequenceEqual(savedFiles) || !source.SequenceEqual(currentFiles))
            throw new InvalidDataException("The literary project or its backup changed while the snapshot was being verified.");
        token.ThrowIfCancellationRequested();
        LiteraryChapterFiles.Write(completionPath, Digest(LiteraryChapterFiles.Read(inventoryPath)));
    }

    private static Inventory ReadInventory(string json, string projectId)
    {
        var inventory = JsonSerializer.Deserialize<Inventory>(json);
        if (inventory?.ProjectId != projectId || inventory.Files is not { Length: > 0 })
            throw new InvalidDataException("The literary migration backup inventory is invalid.");
        return inventory;
    }

    private static string Digest(string text) => Convert.ToHexString(SHA256.HashData(LiteraryChapterFiles.Utf8.GetBytes(text)));

    private static async Task<Entry[]> InspectAsync(string root, CancellationToken token)
    {
        var entries = new List<Entry>();
        foreach (var name in Roots) await VisitAsync(Path.Combine(root, name));
        return entries.OrderBy(item => item.RelativePath, StringComparer.Ordinal).ToArray();

        async Task VisitAsync(string path)
        {
            token.ThrowIfCancellationRequested();
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) when (Path.GetDirectoryName(path) == root) { return; }
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked literary project files cannot be included in the backup.");
            if ((attributes & FileAttributes.Directory) != 0)
            {
                foreach (var child in Directory.EnumerateFileSystemEntries(path)) await VisitAsync(child);
                return;
            }
            entries.Add(await ReadEntryAsync(path, Path.GetRelativePath(root, path), token));
        }
    }

    private static async Task<Entry> ReadEntryAsync(string path, string relative, CancellationToken token)
    {
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
        return new(relative, file.Length, Convert.ToHexString(await SHA256.HashDataAsync(file, token)));
    }

    private static async Task CopyAsync(string root, string backup, Entry entry, CancellationToken token)
    {
        var source = Path.Combine(root, entry.RelativePath);
        var target = Path.Combine(backup, entry.RelativePath);
        SafeUpdatePath.RejectLinks(source);
        SafeUpdatePath.RejectLinks(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        var temporary = Path.Combine(backup, ".copy-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                await input.CopyToAsync(output, token);
                output.Flush(true);
            }
            if (await ReadEntryAsync(temporary, entry.RelativePath, token) != entry)
                throw new InvalidDataException("A literary project file changed while it was being copied.");
            token.ThrowIfCancellationRequested();
            if (File.Exists(target))
            {
                var previous = Path.Combine(backup, ".unverified", Guid.NewGuid().ToString("N"), entry.RelativePath);
                SafeUpdatePath.RejectLinks(previous);
                Directory.CreateDirectory(Path.GetDirectoryName(previous)!);
                File.Replace(temporary, target, previous);
            }
            else File.Move(temporary, target);
        }
        finally { TryDeleteStaging(temporary); }
    }

    private static void TryDeleteStaging(string temporary)
    {
        try { File.Delete(temporary); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { System.Diagnostics.Trace.TraceWarning("Literary migration staging cleanup: {0}", error.Message); }
    }
}
