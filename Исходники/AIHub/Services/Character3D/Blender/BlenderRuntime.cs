using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using Lopata.Updates;

namespace AIHub.Services.Character3D;

/// <summary>Verified, application-owned Blender installation. Never uses PATH or the user's Blender installation.</summary>
internal static class BlenderRuntime
{
    internal const string Id = "character3d-blender";
    internal const string Folder = "blender-4.5.18-windows-x64";
    private const string Digest = "a30713554b8fe83e92114d7792a75cbc5204333b6edd886852c82195572a6c34";
    internal static string Archive => Path.Combine(AppContext.BaseDirectory, "Character3DRuntime", Folder + ".zip");
    internal static string Cache => Path.Combine(AppDataPaths.ComponentRuntimesDirectory, "Blender", "4.5.18");

    internal static async Task<string> EnsureAsync(string archive, string cache, IProgress<string>? progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SafeUpdatePath.RejectLinks(archive);
        SafeUpdatePath.RejectLinks(cache);
        if (!File.Exists(archive)) throw new FileNotFoundException("Character3D.BlenderMissing");
        Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
        await using var lease = await AcquireAsync(cache + ".lock", token);
        await using var stream = File.OpenRead(archive);

        // Always verify the original ZIP before extracting it. A staging verification cannot
        // stand in for the mandatory first audit of the published installation.
        if (!Directory.Exists(cache))
        {
            progress?.Report("prepare");
            await CheckPackageAsync(stream, token);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
            await InstallAsync(zip, cache, token);
        }

        progress?.Report("audit");
        await ComponentAudit.RunAsync(Id, cache, Digest, ct => VerifyAsync(false, ct), ct => VerifyAsync(true, ct), token);
        return Path.Combine(cache, "blender.exe");

        async Task VerifyAsync(bool full, CancellationToken ct)
        {
            if (full) await CheckPackageAsync(stream, ct);
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, true);
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (item.Name.Length == 0) continue;
                var file = Inside(cache, item);
                if (!expected.Add(file) || !File.Exists(file)) throw Damaged();
            }
            if (!expected.Contains(Path.Combine(cache, "blender.exe"))) throw Damaged();
            CheckTree(cache, expected, ct);
            if (!full) return;
            foreach (var item in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (item.Name.Length == 0) continue;
                var file = Inside(cache, item);
                await using var actual = File.OpenRead(file);
                if (actual.Length != item.Length) throw Damaged();
                await using var original = item.Open();
                var actualHash = await SHA256.HashDataAsync(actual, ct);
                var expectedHash = await SHA256.HashDataAsync(original, ct);
                if (!actualHash.AsSpan().SequenceEqual(expectedHash)) throw Damaged();
            }
        }
    }

    private static void CheckTree(string folder, HashSet<string> expected, CancellationToken token)
    {
        foreach (var entry in new DirectoryInfo(folder).EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw Damaged();
            if (entry is DirectoryInfo sub)
            {
                CheckTree(sub.FullName, expected, token);
                continue;
            }
            if (!expected.Contains(entry.FullName) &&
                !(entry.Extension == ".pyc" && Path.GetFileName(folder) == "__pycache__"))
                throw Damaged();
        }
    }

    private static async Task CheckPackageAsync(FileStream input, CancellationToken token)
    {
        input.Position = 0;
        var hash = await SHA256.HashDataAsync(input, token);
        if (Convert.ToHexStringLower(hash) != Digest) throw Damaged();
        input.Position = 0;
    }

    private static async Task InstallAsync(ZipArchive zip, string cache, CancellationToken token)
    {
        var stage = cache + ".stage-" + Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(stage);
        var published = false;
        try
        {
            foreach (var item in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (item.Name.Length == 0) continue;
                var file = Inside(stage, item);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await using var source = item.Open();
                await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await source.CopyToAsync(output, token);
                if (output.Length != item.Length) throw Damaged();
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, cache);
            published = true;
            ComponentAudit.Invalidate(cache);
        }
        finally
        {
            if (!published && Directory.Exists(stage))
            {
                SafeUpdatePath.RejectLinks(stage);
                Directory.Delete(stage, true);
            }
        }
    }

    private static string Inside(string folder, ZipArchiveEntry entry)
    {
        if (!entry.FullName.StartsWith(Folder + "/", StringComparison.Ordinal) ||
            (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
            ((entry.ExternalAttributes >> 16) & 0xf000) is not (0 or 0x8000))
            throw Damaged();
        var relative = entry.FullName[(Folder.Length + 1)..];
        if (relative.Contains(':') || relative.Contains('\\') ||
            relative.Split('/').Any(s => s is "" or "." or ".." || s.EndsWith(' ') || s.EndsWith('.')))
            throw Damaged();
        var path = Path.GetFullPath(Path.Combine(folder, relative));
        return path.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            ? path : throw Damaged();
    }

    private static async Task<FileStream> AcquireAsync(string path, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            SafeUpdatePath.RejectLinks(path);
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException e) when ((e.HResult & 0xffff) is 32 or 33) { await Task.Delay(150, token); }
        }
    }

    private static InvalidDataException Damaged() => new("Character3D.BlenderDamaged");
}
