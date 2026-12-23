using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipProjectArchive
{
    private static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private async Task<SongClipProject> ReadAsync(string path, bool includeProgress, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(path);
        await using var input = File.OpenRead(path);
        if (input.Length > MaxTotal + MaxDocument) throw new InvalidDataException(Error);
        using var zip = new ZipArchive(input, ZipArchiveMode.Read);
        var index = await ReadIndexAsync(zip, token);
        if (!index.Remove(DocumentName, out var item)) throw new InvalidDataException(Error);
        var bytes = await ReadDocumentAsync(zip.GetEntry(DocumentName)!, MaxDocument, item.Sha256, token);
        var document = JsonSerializer.Deserialize<Document>(bytes, Strict) ?? throw new InvalidDataException(Error);
        var draft = document.Project;
        draft.Check();
        // An entry name is never a destination path. Each expected input has one
        // assigned slot. Ignore no unrecognised parts, even when skipping progress.
        var parts = new List<(Input Input, Part Part)>();
        foreach (var source in draft.Inputs())
        {
            var entry = index.Values.FirstOrDefault(part => part.Name.StartsWith(source.Stem + ".", StringComparison.Ordinal))
                ?? throw new InvalidDataException(Error);
            var extension = Path.GetExtension(entry.Name);
            source.CheckExtension(extension);
            if (entry.Name != source.Stem + extension || source.ExpectedHash is { } hash && entry.Sha256 != hash)
                throw new InvalidDataException(Error);
            parts.Add((source, entry));
            index.Remove(entry.Name);
        }
        var resume = index.Remove(ProgressName, out var progress);
        if (index.Count > MaxScenes || index.Keys.Any(name => !SceneName(name)) || resume != (index.Count > 0))
            throw new InvalidDataException(Error);

        token.ThrowIfCancellationRequested();
        using var settings = ManagedWorkStorage.Current.PinSettings();
        var id = Guid.NewGuid().ToString("N");
        var project = draft.Restore(id);
        var destination = store.Folder(id);
        SafeUpdatePath.RejectLinks(destination);
        var parent = Path.GetDirectoryName(destination)!;
        var suffix = Guid.NewGuid().ToString("N");
        var scratch = Path.Combine(parent, ".import-" + suffix);
        if (Directory.Exists(destination) || Directory.Exists(scratch)) throw new IOException(Error);
        SafeUpdatePath.RejectLinks(scratch);
        using var capacity = store.ReserveArchive(parent, parts.Sum(pair => pair.Part.Size) + bytes.Length * 2L +
            (includeProgress ? index.Values.Sum(entry => entry.Size) + (progress?.Size ?? 0) : 0));
        var staging = new SongClipStore(scratch);
        var folder = staging.Folder(id);
        Directory.CreateDirectory(scratch);
        try
        {
            var sourceFolder = staging.Folder(draft.Id);
            Directory.CreateDirectory(sourceFolder);
            var links = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var (source, part) in parts)
            {
                // H3 requires distinct paths for separate pictures even when two cards
                // refer to identical bytes. A linked file gets its own private copy.
                var name = source.Linked ? Digest(System.Text.Encoding.UTF8.GetBytes(source.LogicalName)) : part.Sha256;
                var physical = $"attachments/{name}{Path.GetExtension(part.Name)}";
                var target = SafeUpdatePath.Resolve(sourceFolder, physical);
                await ExtractAsync(zip, part, target, token);
                if (source.Linked) links.Add(source.LogicalName, physical);
                if (source.LogicalName == draft.Song) project.ImportedSongSha256 = part.Sha256;
            }
            Relink(sourceFolder, sourceFolder, links);
            await RestoreEditorAsync(staging, document, id, links, token);
            staging.Save(project);
            var withProgress = includeProgress && resume;
            if (withProgress)
            {
                try
                {
                    var data = await ReadDocumentAsync(zip.GetEntry(ProgressName)!, MaxDocument, progress!.Sha256, token);
                    var incoming = SafeUpdatePath.Resolve(folder, "incoming");
                    var videos = new Dictionary<string, string>(StringComparer.Ordinal);
                    foreach (var scene in index.Values)
                    {
                        var key = Path.GetFileName(scene.Name);
                        var output = SafeUpdatePath.Resolve(incoming, key);
                        await ExtractAsync(zip, scene, output, token);
                        videos.Add(key, output);
                    }
                    await SongClipPortableCheckpoint.RestoreAsync(staging, project, data, videos,
                        modelsRoot, connections, token);
                    Directory.Delete(incoming);
                    staging.Save(project);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    throw new SongClipProgressUnavailableException(ex);
                }
            }

            // Publish only a complete independent copy. Updating our own staged links here
            // keeps all production-path lookups out of validation and checkpoint creation.
            Relink(folder, destination, links);
            token.ThrowIfCancellationRequested();
            SafeUpdatePath.RejectLinks(destination);
            SafeUpdatePath.RejectLinks(folder);
            Directory.Move(folder, destination);
            if (withProgress)
            {
                try { SongClipPortableCheckpoint.RegisterPaused(store, project, controller ?? ApplicationBackgroundOperations.Current); }
                catch (Exception ex)
                {
                    Directory.Move(destination, folder);
                    throw new SongClipProgressUnavailableException(ex);
                }
            }
            return project;
        }
        finally { SongClipStore.RemoveArchiveStage(parent, suffix); }
    }

    private static void Relink(string folder, string target, IReadOnlyDictionary<string, string> links)
    {
        foreach (var (name, physical) in links)
            SongClipStore.Atomic(SafeUpdatePath.Resolve(folder, name), SafeUpdatePath.Resolve(target, physical));
    }

    private static async Task ExtractAsync(ZipArchive zip, Part part, string target, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        SafeUpdatePath.RejectLinks(target);
        await using var input = zip.GetEntry(part.Name)!.Open();
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None,
            131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (await TransferAsync(part.Name, input, output, part.Size, token) != part.Sha256)
            throw new InvalidDataException(Error);
        await output.FlushAsync(token);
    }
}

internal sealed partial class SongClipStore
{
    internal IDisposable? ReserveArchive(string parent, long bytes) =>
        directory is null ? ManagedWorkStorage.Current.Reserve(parent, bytes) : null;

    internal static void RemoveArchiveStage(string parent, string suffix)
    {
        var path = SafeUpdatePath.Resolve(parent, ".import-" + Guid.ParseExact(suffix, "N").ToString("N"));
        if (Directory.Exists(path)) DeleteIntermediate(new DirectoryInfo(path));
    }
}
