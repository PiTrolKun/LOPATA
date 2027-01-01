using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace AIHub.Services;

internal static class MusicAceSource
{
    private static readonly SemaphoreSlim Gate = new(1);
    internal const string ArchiveDigest = "BA8D5E5874F61140C2EC15FB9BFE36ABDF22B63BC7A7A7476EE8ECE0D1387D5B";
    internal const string ManifestDigest = "30A8D64E4D945F6C5E633F268554081F146FA6CE38868AE34A7001D06540E04E";
    internal static string ArchivePath => Path.Combine(AppContext.BaseDirectory, "MusicAceRuntime", "source.zip");
    private static string SourceDirectory(string appData) => Path.Combine(appData, "Music", "AceSource", MusicAceCatalog.SourceRevision);
    internal static string DirectoryPath => SourceDirectory(AppDataPaths.BaseDirectory);
    internal static Task VerifyAsync(CancellationToken token) => VerifyAsync(AppDataPaths.BaseDirectory, token);

    internal static async Task VerifyAsync(string appData, CancellationToken token)
    {
        var root = SourceDirectory(appData);
        Lopata.Updates.SafeUpdatePath.RejectLinks(root);
        // A retired cache may have an old receipt and its directory tree, but no payload.
        using var force = File.Exists(Path.Combine(root, "manifest.json")) ? null : ComponentAudit.ForceFull();
        await ComponentAudit.RunAsync("Music.Ace.Source", root, MusicAceCatalog.SourceRevision + ArchiveDigest,
            ct => PresenceAsync(root, ct), ct => VerifyFullAsync(root, ct), token);
    }
    private static async Task PresenceAsync(string root, CancellationToken token)
    {
        if (!File.Exists(ArchivePath)) throw new FileNotFoundException("Missing ACE source archive.");
        await using var input = File.OpenRead(RuntimeFileAudit.Contained(root, "manifest.json"));
        var manifest = await JsonSerializer.DeserializeAsync<Manifest>(input, cancellationToken: token)
            ?? throw new InvalidDataException("Missing ACE source manifest.");
        if (manifest.Revision != MusicAceCatalog.SourceRevision || manifest.Files.Count < 10)
            throw new InvalidDataException("Unsupported ACE engine revision.");
        foreach (var relative in manifest.Files.Keys)
            if (!File.Exists(RuntimeFileAudit.Contained(root, relative)))
                throw new FileNotFoundException("Missing ACE source file: " + relative);
    }
    private static async Task VerifyFullAsync(string root, CancellationToken token)
    {
        await Gate.WaitAsync(token);
        try {
            Lopata.Updates.SafeUpdatePath.RejectLinks(ArchivePath);
            await using (var archive = File.OpenRead(ArchivePath))
                if (archive.Length != 2_157_596 || Convert.ToHexString(await SHA256.HashDataAsync(archive, token)) != ArchiveDigest)
                    throw new InvalidDataException("ACE source archive integrity failure.");
            Lopata.Updates.SafeUpdatePath.RejectLinks(root);
            if (!File.Exists(Path.Combine(root, "manifest.json"))) {
                var staging = root + "." + Guid.NewGuid().ToString("N") + ".partial";
                if (!Path.GetFullPath(staging).StartsWith(Path.GetFullPath(root) + ".", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("ACE source staging path escapes cache.");
                Directory.CreateDirectory(staging);
                try {
                    var artifact = new PinnedPythonArtifact("ACE source", MusicAceCatalog.SourceRevision, "source.zip",
                        2_157_596, ArchiveDigest, new("https://github.com/ace-step/ACE-Step-1.5"));
                    await PythonWheelExtractor.ExtractAsync(artifact, ArchivePath, staging, token, wheelLayout: false);
                    await VerifyDirectoryAsync(staging, token);
                    RemoveRetiredSkeleton(root, staging, token);
                    token.ThrowIfCancellationRequested(); Directory.Move(staging, root); ComponentAudit.Invalidate(root);
                }
                finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            }
            await VerifyDirectoryAsync(root, token);
        }
        finally { Gate.Release(); }
    }

    // RetiredMusicAceCleanup removes only pinned files. Accept only empty directories
    // also present in the verified archive. A new file racing the check blocks deletion.
    private static void RemoveRetiredSkeleton(string root, string staging, CancellationToken token)
    {
        Lopata.Updates.SafeUpdatePath.RejectLinks(root);
        if (!Directory.Exists(root)) return;
        var directories = new List<string> { root };
        for (var index = 0; index < directories.Count; index++)
        {
            token.ThrowIfCancellationRequested();
            var parent = directories[index];
            Lopata.Updates.SafeUpdatePath.RejectLinks(parent);
            foreach (var entry in Directory.EnumerateFileSystemEntries(parent))
            {
                Lopata.Updates.SafeUpdatePath.RejectLinks(entry);
                if (!Directory.Exists(entry) || !Directory.Exists(Path.Combine(staging, Path.GetRelativePath(root, entry))))
                    throw new InvalidDataException("Unrecognized contents in ACE source cache without a manifest.");
                directories.Add(entry);
            }
        }
        for (var index = directories.Count - 1; index >= 0; index--)
        {
            token.ThrowIfCancellationRequested();
            Lopata.Updates.SafeUpdatePath.RejectLinks(directories[index]);
            Directory.Delete(directories[index], recursive: false);
        }
    }

    internal static async Task VerifyDirectoryAsync(string root, CancellationToken token)
    {
        var files = await ReadPinnedFilesAsync(root, token);
        var manifestPath = Path.Combine(root, "manifest.json");
        var prefix = Path.GetFullPath(root) + Path.DirectorySeparatorChar;
        var known = files.Keys.Select(p => Path.GetFullPath(Path.Combine(root, p))).Append(manifestPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            if (!known.Contains(Path.GetFullPath(path))) throw new InvalidDataException("Unexpected file in ACE source bundle: " + path);
        foreach (var (relative, expected) in files) {
            var path = Path.GetFullPath(Path.Combine(root, relative));
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("ACE source path escapes bundle.");
            Lopata.Updates.SafeUpdatePath.RejectLinks(path);
            await using var file = File.OpenRead(path);
            if (!Convert.ToHexString(await SHA256.HashDataAsync(file, token)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ACE source integrity failure: " + relative);
        }
    }

    internal static async Task<IReadOnlyDictionary<string, string>> ReadPinnedFilesAsync(string root, CancellationToken token)
    {
        var manifestPath = RuntimeFileAudit.Contained(root, "manifest.json");
        await using var input = File.OpenRead(manifestPath);
        if (Convert.ToHexString(await SHA256.HashDataAsync(input, token)) != ManifestDigest)
            throw new InvalidDataException("ACE source manifest integrity failure.");
        input.Position = 0;
        var manifest = await JsonSerializer.DeserializeAsync<Manifest>(input, cancellationToken: token)
            ?? throw new InvalidDataException("Missing ACE source manifest.");
        if (manifest.Revision != MusicAceCatalog.SourceRevision || manifest.Files.Count < 10)
            throw new InvalidDataException("Unsupported ACE engine revision.");
        return manifest.Files;
    }
    private sealed record Manifest(string Revision, Dictionary<string, string> Files);
}
