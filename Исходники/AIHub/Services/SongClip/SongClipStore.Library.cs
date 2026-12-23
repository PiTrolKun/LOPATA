using System.IO;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipStore
{
    internal sealed record Library(SongClipProject[] Projects, int Unavailable);
    internal sealed record AttemptFolder(string Id, string ProjectId, string Path);
    internal sealed record LibraryIndex(ILookup<string, AttemptFolder> Attempts, HashSet<string> Shared, bool Complete);

    private IEnumerable<string> ProjectIds() => directory is null ? ManagedWorkStorage.Current.Jobs(family)
        : Directory.Exists(Root) ? Directory.EnumerateDirectories(Root).Select(Path.GetFileName).OfType<string>() : [];

    internal Library ReadLibrary(CancellationToken token)
    {
        var items = new List<SongClipProject>();
        var missing = 0;
        foreach (var id in ProjectIds().Where(id => Guid.TryParseExact(id, "N", out _)))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var folder = Folder(id);
                var document = Path.Combine(folder, "project.json");
                SafeUpdatePath.RejectLinks(document);
                if (!File.Exists(document)) continue;
                var p = Load(id);
                if (p.Results is null || p.Results.Any(r => r is null || r.Id is null || r.File is null || r.Model is null)
                    || p.Settings?.Motion is null) throw new InvalidDataException();
                if (HasDraftContent(p) || HasStoredMaterial(folder)) items.Add(p);
            }
            catch (Exception e) when (LibraryReadError(e) || e is NullReferenceException) { ++missing; }
        }
        return new(items.ToArray(), missing);
    }

    internal static bool LibraryReadError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or JsonException or ArgumentException or NotSupportedException;

    internal SongClipProject SetLibraryFlags(string id, bool? pinned = null, bool? hidden = null)
    {
        var path = Path.Combine(Folder(id), "project.json");
        SafeUpdatePath.RejectLinks(path);
        var project = Load(id);
        project.Pinned = pinned ?? project.Pinned;
        project.Hidden = hidden ?? project.Hidden;
        Atomic(path, project);
        return project;
    }

    internal bool CanExportTo(string id, string path)
    {
        var target = Path.GetFullPath(path);
        SafeUpdatePath.RejectLinks(target);
        if (target.StartsWith(Folder(id) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return false;
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(target)!); dir != null; dir = dir.Parent)
        {
            if (dir.Name.Equals("SongClip", StringComparison.OrdinalIgnoreCase) &&
                (Directory.Exists(Path.Combine(dir.FullName, "Projects")) || Directory.Exists(Path.Combine(dir.FullName, "Attempts"))))
                return false;
        }
        return true;
    }

    // One pass over addresses, not one pass per card. A saved source can be an
    // attachment of another project. Never follow it when measuring or erasing.
    internal LibraryIndex IndexLibrary(CancellationToken token)
    {
        var shared = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var attempts = new List<AttemptFolder>();
        bool complete = true;
        foreach (var id in ProjectIds().Where(id => Guid.TryParseExact(id, "N", out _)))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var folder = Folder(id);
                var sources = Path.Combine(folder, "sources");
                SafeUpdatePath.RejectLinks(sources);
                if (!Directory.Exists(sources)) continue;
                foreach (var path in Directory.EnumerateFiles(sources, "*.json"))
                {
                    SafeUpdatePath.RejectLinks(path);
                    if (new FileInfo(path).Length > 65536) { complete = false; continue; }
                    if (JsonSerializer.Deserialize<string>(File.ReadAllText(path)) is { } source && Path.IsPathFullyQualified(source))
                    {
                        source = Path.GetFullPath(source);
                        if (!source.StartsWith(Path.Combine(folder, "attachments") + Path.DirectorySeparatorChar,
                            StringComparison.OrdinalIgnoreCase)) shared.Add(source);
                    }
                }
            }
            catch (Exception e) when (LibraryReadError(e)) { complete = false; }
        }

        if (directory is null)
        {
            var storage = ManagedWorkStorage.Current;
            foreach (var id in storage.Jobs("SongClip/Attempts"))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    var path = storage.ManagedFolder("SongClip/Attempts", id)
                        ?? storage.LegacyJob("SongClip/Attempts", id);
                    if (ReadAttempt(path, id) is { } attempt) attempts.Add(attempt);
                }
                catch (Exception e) when (LibraryReadError(e)) { complete = false; }
            }
        }
        return new(attempts.ToLookup(x => x.ProjectId, StringComparer.OrdinalIgnoreCase), shared, complete);
    }

    private static AttemptFolder? ReadAttempt(string path, string id)
    {
        var snapshot = Path.Combine(path, "snapshot.json");
        SafeUpdatePath.RejectLinks(snapshot);
        if (!File.Exists(snapshot)) return null;
        if (!Path.IsPathFullyQualified(path) || !Path.GetFileName(path).Equals(id, StringComparison.OrdinalIgnoreCase)
            || !Path.GetFileName(Path.GetDirectoryName(path))!.Equals("attempts", StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException();
        using var input = File.OpenRead(snapshot);
        using var json = JsonDocument.Parse(input);
        var root = json.RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("Id", out var key)
            && key.ValueKind == JsonValueKind.String && key.GetString() == id
            && root.TryGetProperty("ProjectId", out var owner) && owner.ValueKind == JsonValueKind.String
            && owner.GetString() is { } project && Guid.TryParseExact(project, "N", out _)
            ? new(id, project, Path.GetFullPath(path)) : null;
    }
}
