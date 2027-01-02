using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.CharacterCards;

/// <summary>The archive owns all project state. The adjacent PNGs are disposable exports.</summary>
internal sealed class CardStore
{
    internal const string Extension = ".lopata2d";
    private const string ArchiveName = "character" + Extension;
    private const string HeaderName = "project.json";
    private const int MaxHeader = 32 * 1024 * 1024;
    private const int MaxCard = 16 * 1024 * 1024;
    private static readonly Lock Writes = new();
    private sealed record Archive(int Schema, CardProject Project, Dictionary<string, string> Sha256, OutputProvenance Provenance);

    internal CardStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    internal string Root { get; }

    internal IReadOnlyList<CardProject> List()
    {
        if (!Directory.Exists(Root)) return [];
        SafeUpdatePath.RejectLinks(Root);
        var projects = new List<CardProject>();
        foreach (var dir in Directory.EnumerateDirectories(Root, "*--*"))
        {
            var id = Path.GetFileName(dir).Split("--", StringSplitOptions.None)[^1];
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            try
            {
                using var zip = Open(Path.Combine(dir, ArchiveName));
                projects.Add(Header(zip, id).Project);
            }
            // An inaccessible or damaged project must not hide the rest of the library.
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { }
        }
        return projects.OrderByDescending(item => item.Looks[^1].Created).ToArray();
    }

    internal CardProject Load(string projectId)
    {
        using var zip = Open(Locate(projectId));
        return Header(zip, projectId).Project;
    }

    internal byte[] Read(string projectId, string lookId)
    {
        using var zip = Open(Locate(projectId));
        var archive = Header(zip, projectId);
        if (!archive.Project.HasLook(lookId)) throw Invalid();
        return Picture(zip, archive, lookId);
    }

    internal void Save(CardProject project)
    {
        lock (Writes)
        {
            var path = Locate(project.Id);
            Commit(path, project, null, null);
        }
    }

    internal CardProject RemoveLook(CardProject current, string lookId)
    {
        lock (Writes)
        {
            var project = Load(current.Id);
            if (current.Revision != project.Revision) throw new InvalidOperationException("Cards.ArchiveChanged");
            var index = project.Looks.FindIndex(look => look.Id == lookId);
            if (index <= 0) throw Invalid(); // The first sheet anchors every wardrobe request.
            project.Looks.RemoveAt(index);
            if (project.SelectedId == lookId) project.SelectedId = project.Looks[index - 1].Id;
            foreach (var message in project.Messages.Where(m => m.LookId == lookId))
                project.Hidden.Remove(message.Id);
            project.Messages.RemoveAll(m => m.LookId == lookId);
            Commit(Locate(project.Id), project, null, null, lookId);
            return project;
        }
    }

    internal void Add(CardProject project, CardLook look, byte[] png)
    {
        if (!SafeId(look.Id) || string.IsNullOrWhiteSpace(look.Title)) throw Invalid();
        lock (Writes)
        {
            var path = Locate(project.Id, project.Name);
            var directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            SafeUpdatePath.RejectLinks(path);
            if (File.Exists(path))
            {
                using var existing = Open(path);
                var actual = Header(existing, project.Id).Project;
                // Recovery can replay the last command after the archive has already been replaced.
                if (actual.HasLook(look.Id))
                {
                    if (project.Revision != actual.Revision)
                    {
                        project.Name = actual.Name;
                        project.Age = actual.Age;
                        project.Gender = actual.Gender;
                        project.Beige = actual.Beige;
                        project.ShapeOrigin = actual.ShapeOrigin;
                        project.Looks = actual.Looks;
                        project.SelectedId = actual.SelectedId;
                        project.Messages = actual.Messages;
                        project.Hidden = actual.Hidden;
                        project.Summary = actual.Summary;
                        project.Draft = actual.Draft;
                        project.AdvisorMeter = actual.AdvisorMeter;
                        project.SampleName = actual.SampleName;
                        project.Revision = actual.Revision;
                    }
                    return;
                }
            }

            if (png.Length is 0 or > MaxCard) throw Invalid();
            var staged = Temp(directory);
            try
            {
                using (var file = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(png);
                    file.Flush(true);
                }
                var facts = CardImages.Validate(staged, png);
                var selected = project.SelectedId;
                project.Looks.Add(look);
                project.SelectedId = look.Id;
                try { Commit(path, project, png, facts); }
                catch
                {
                    project.Looks.RemoveAt(project.Looks.Count - 1);
                    project.SelectedId = selected;
                    throw;
                }
                // Never overwrite a renamed or modified export, or use one to reconstruct a project.
                var stem = $"{project.Looks.Count - 1:D3} - {Label(look.Title)}";
                var copy = Path.Combine(directory, stem + ".png");
                if (File.Exists(copy) || Directory.Exists(copy)) copy = Path.Combine(directory, $"{stem} - {Guid.NewGuid():N}.png");
                try { File.Move(staged, copy, overwrite: false); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    throw new IOException("Cards.CopyFailed", e);
                }
            }
            finally { File.Delete(staged); }
        }
    }

    private string Locate(string id, string? newName = null)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw Invalid();
        SafeUpdatePath.RejectLinks(Root);
        var matches = Directory.Exists(Root) ? Directory.GetDirectories(Root, "*--" + id) : [];
        if (matches.Length > 1 || (matches.Length == 0 && string.IsNullOrWhiteSpace(newName))) throw Invalid();
        var directory = matches.Length == 1 ? matches[0] : Path.Combine(Root, $"{Label(newName!)}--{id}");
        var path = Path.Combine(directory, ArchiveName);
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    private static string Label(string text)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string(text.Take(64).Select(c => invalid.Contains(c) || c == '.' ? '_' : c).ToArray()).Trim();
        if (safe.Length > 0 && char.IsHighSurrogate(safe[^1])) safe = safe[..^1];
        return safe.Length > 0 ? safe : "_";
    }

    private static string Temp(string directory) => Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
    private static string EntryName(string id) => $"looks/{id}.png";
    private static bool SafeId(string id) => id is { Length: > 0 and <= 80 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
    private static InvalidDataException Invalid() => new("Cards.ArchiveInvalid");

    private static ZipArchive Open(string path)
    {
        SafeUpdatePath.RejectLinks(path);
        // A preview can finish reading its old snapshot while a background save publishes the new one.
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        try { return new ZipArchive(stream, ZipArchiveMode.Read); }
        catch (Exception e)
        {
            stream.Dispose();
            if (e is InvalidDataException) throw new InvalidDataException("Cards.ArchiveInvalid", e);
            throw;
        }
    }

    private static Archive Header(ZipArchive zip, string id)
    {
        try
        {
            var archive = JsonSerializer.Deserialize<Archive>(ReadEntry(zip, HeaderName, MaxHeader)) ?? throw Invalid();
            Validate(archive, id);
            if (zip.Entries.Count != archive.Project.Looks.Count + 1
                || archive.Project.Looks.Any(look => zip.GetEntry(EntryName(look.Id)) is not { Length: > 0 and <= MaxCard }))
                throw Invalid();
            return archive;
        }
        catch (Exception e) when (e is JsonException or InvalidDataException or EndOfStreamException)
        {
            throw new InvalidDataException("Cards.ArchiveInvalid", e);
        }
    }

    private static void Validate(Archive archive, string id)
    {
        var p = archive.Project;
        if (archive.Schema != 1 || p is null || p.Id != id || string.IsNullOrWhiteSpace(p.Name)
            || !Enum.IsDefined(p.Gender) || p.Age is < 1 or > 999 || (p.Age < 18 && !p.Beige) || p.Revision < 1
            || p.ShapeOrigin is { IsValid: false }
            || p.Looks is not { Count: > 0 } || p.Messages is null || p.Hidden is null || p.Draft is null
            || p.Messages.Any(m => m is null || m.Text is null || m.Kind is null || m.Id is null)
            || archive.Provenance is not { Program: "LOPATA", Scenario: "character-cards/project", Models: not null }
            || archive.Provenance.Models.Any(model => model is null)
            || archive.Sha256 is null || archive.Sha256.Count != p.Looks.Count
            || p.Looks.Any(l => l is null || !SafeId(l.Id) || string.IsNullOrWhiteSpace(l.Title)
                || archive.Sha256.GetValueOrDefault(l.Id) is not { Length: 64 })
            || p.Looks.Select(l => l.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != p.Looks.Count
            || !p.HasLook(p.SelectedId)) throw Invalid();
    }

    private static byte[] ReadEntry(ZipArchive zip, string name, int maximum)
    {
        var entry = zip.GetEntry(name) ?? throw Invalid();
        if (entry.Length < 1 || entry.Length > maximum) throw Invalid();
        var bytes = new byte[(int)entry.Length];
        using var source = entry.Open();
        source.ReadExactly(bytes);
        if (source.ReadByte() != -1) throw Invalid();
        return bytes;
    }

    private static byte[] Picture(ZipArchive zip, Archive archive, string id)
    {
        var bytes = ReadEntry(zip, EntryName(id), MaxCard);
        if (archive.Sha256[id] != Convert.ToHexString(SHA256.HashData(bytes))) throw Invalid();
        return bytes;
    }

    private static void Write(ZipArchive zip, string key, byte[] bytes)
    {
        using var stream = zip.CreateEntry(key, CompressionLevel.NoCompression).Open();
        stream.Write(bytes);
    }

    private static void Commit(string path, CardProject project, byte[]? png, OutputProvenance? added, string? removedId = null)
    {
        if (project.Looks.Count == 0) throw Invalid();
        var temp = Temp(Path.GetDirectoryName(path)!);
        var revision = project.Revision;
        try
        {
            var exists = File.Exists(path);
            using (var previous = exists ? Open(path) : null)
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var old = previous is null ? null : Header(previous, project.Id);
                var retained = project.Looks.Count - (png is null ? 0 : 1);
                var survivors = old?.Project.Looks.Where(look => look.Id != removedId).ToArray() ?? [];
                if ((old?.Project.Revision ?? 0) != revision || survivors.Length != retained
                    || old is not null && old.Project.ShapeOrigin != project.ShapeOrigin
                    || !survivors.SequenceEqual(project.Looks.Take(retained)))
                    throw new InvalidOperationException("Cards.ArchiveChanged");

                var hashes = old?.Sha256 ?? [];
                if (removedId is not null && (old is null || old.Project.Looks[0].Id == removedId || !hashes.Remove(removedId)))
                    throw Invalid();
                if (png is not null && !hashes.TryAdd(project.Looks[^1].Id, Convert.ToHexString(SHA256.HashData(png)))) throw Invalid();
                var provenance = new OutputProvenance
                {
                    Scenario = "character-cards/project", CreatedUtc = project.Looks[0].Created.ToUniversalTime(),
                    Author = old?.Provenance.Author ?? added?.Author,
                    Models = (old?.Provenance.Models ?? []).Concat(added?.Models ?? []).Distinct().ToArray(),
                    ModelScope = "cards", ModelHistory = "recorded-cards; original-source-history-unknown"
                };
                _ = provenance.Json();
                project.Revision = checked(revision + 1);
                var header = new Archive(1, project, hashes, provenance);
                Validate(header, project.Id);
                var json = JsonSerializer.SerializeToUtf8Bytes(header);
                if (json.Length > MaxHeader) throw Invalid();
                using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    Write(zip, HeaderName, json);
                    if (old is not null)
                        foreach (var look in survivors)
                            Write(zip, EntryName(look.Id), Picture(previous!, old, look.Id));
                    if (png is not null) Write(zip, EntryName(project.Looks[^1].Id), png);
                }
                file.Flush(true);
            }
            File.Move(temp, path, overwrite: exists);
        }
        catch
        {
            project.Revision = revision;
            throw;
        }
        finally { File.Delete(temp); }
    }
}
