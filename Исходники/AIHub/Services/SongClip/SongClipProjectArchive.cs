using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal sealed record SongClipArchiveEstimate(long ProjectBytes, long ProgressBytes, int CompletedScenes)
{
    internal bool HasScenes { get; init; }
    internal bool CanResume => CompletedScenes > 0;
}

internal sealed class SongClipProgressUnavailableException(Exception? inner = null)
    : IOException("SongClip.Archive.ProgressUnavailable", inner);

/// <summary>Portable inputs only. Never enumerate a project tree to decide what to share.</summary>
internal sealed partial class SongClipProjectArchive(SongClipStore store, string modelsRoot = "", int connections = 1,
    BackgroundOperationController? controller = null)
{
    private const string Format = "LOPATA.SongClip";
    private const int Version = 1;
    private const string DocumentName = "project.json";
    private const string ProgressName = "progress/checkpoint.json";
    private const string ManifestName = "manifest.json";
    private const string Operation = "song-clip/share";
    private const int MaxDocument = 32 * 1024 * 1024;
    private const int MaxManifest = 2 * 1024 * 1024;
    private const int MaxScenes = 4096;
    private const int MaxReferences = 1024;
    private const long MaxTotal = 64L << 30;
    private const long MaxMedia = 1L << 30;
    private const string Error = "SongClip.Archive.Invalid";
    private sealed record Part(string Name, long Size, string Sha256);
    private sealed record DirectoryRecord(string Format, int Version, OutputProvenance Origin, Part[] Entries);

    private sealed record FileSource(string Name, string Path, long Size, string? ExpectedHash = null);
    private sealed record Package(byte[] Document, FileSource[] Media, SongClipPortablePlan? Progress,
        FileSource[] Clips, OutputProvenance Origin, bool HasScenes);

    // Keep source inspection, ZIP directory parsing, compression and cleanup off the dispatcher.
    internal Task<SongClipArchiveEstimate> EstimateAsync(SongClipProject project, CancellationToken token) =>
        Task.Run(async () =>
        {
            var package = await PrepareAsync(project, progress: true, required: false, token);
            return new SongClipArchiveEstimate(package.Media.Sum(file => file.Size) + package.Document.Length,
                package.Clips.Sum(file => file.Size) + (package.Progress?.Metadata.Length ?? 0),
                package.Progress?.CompletedScenes ?? 0) { HasScenes = package.HasScenes };
        }, token);

    internal Task ExportAsync(SongClipProject project, string path, bool includeProgress, CancellationToken token) =>
        Task.Run(async () =>
        {
            var full = Path.GetFullPath(path);
            SafeUpdatePath.RejectLinks(full);
            if (File.Exists(full)) throw new IOException(Error);
            var package = await PrepareAsync(project, includeProgress, includeProgress, token);
            var stage = Path.Combine(Path.GetDirectoryName(full)!, "." + Guid.NewGuid().ToString("N") + ".tmp");
            var target = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                131072, FileOptions.Asynchronous | FileOptions.SequentialScan);
            try
            {
                await using (target)
                {
                    await WritePackageAsync(target, package, token);
                    target.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                if (SongClipLibraryEntry.Writing(project.Id, controller)) throw new IOException("SongClip.Library.RunningShare");
                File.Move(stage, full, overwrite: false);
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }, token);

    private static async Task WritePackageAsync(Stream target, Package package, CancellationToken token)
    {
        var entries = new List<Part>();
        using var zip = new ZipArchive(target, ZipArchiveMode.Create, leaveOpen: true);
        await WriteDocumentAsync(zip, entries, DocumentName, package.Document, token);
        foreach (var source in package.Media)
            await WriteFileAsync(zip, entries, source, token);
        if (package.Progress is { } progress)
        {
            await WriteDocumentAsync(zip, entries, ProgressName, progress.Metadata, token);
            foreach (var clip in package.Clips)
                await WriteFileAsync(zip, entries, clip, token);
        }
        var directory = JsonSerializer.SerializeToUtf8Bytes(new DirectoryRecord(Format, Version, package.Origin, [.. entries]));
        if (directory.Length > MaxManifest) throw new InvalidDataException(Error);
        zip.Comment = Format + "/" + Version + " " + Digest(directory);
        await WriteDocumentAsync(zip, entries, ManifestName, directory, token);
    }

    internal static Task<bool> HasProgressAsync(string path, CancellationToken token) =>
        Task.Run(async () =>
        {
            SafeUpdatePath.RejectLinks(path);
            await using var input = File.OpenRead(path);
            if (input.Length > MaxTotal + MaxDocument) throw new InvalidDataException(Error);
            using var zip = new ZipArchive(input, ZipArchiveMode.Read);
            return (await ReadIndexAsync(zip, token)).ContainsKey(ProgressName);
        }, token);

    internal Task<SongClipProject> ImportAsync(string path, bool includeProgress, CancellationToken token) =>
        Task.Run(async () =>
        {
            try { return await ReadAsync(Path.GetFullPath(path), includeProgress, token); }
            catch (Exception ex) when (ex is JsonException or FormatException or ArgumentException or NullReferenceException
                or IndexOutOfRangeException or OverflowException or KeyNotFoundException)
            {
                throw new InvalidDataException(Error, ex);
            }
        }, token);

    private async Task<Package> PrepareAsync(SongClipProject project, bool progress, bool required, CancellationToken token)
    {
        if (SongClipLibraryEntry.Writing(project.Id, controller)) throw new IOException("SongClip.Library.RunningShare");
        if (project.LibraryVersion != Version) throw new InvalidDataException(Error);
        var draft = Draft.From(project);
        draft.Check();
        var media = draft.Inputs().Select(input =>
        {
            token.ThrowIfCancellationRequested();
            SafeUpdatePath.RejectLinks(Path.Combine(store.Folder(project.Id), input.LogicalName));
            var path = store.Resolve(project.Id, input.LogicalName);
            var extension = Path.GetExtension(path).ToLowerInvariant();
            input.CheckExtension(extension);
            return Source(input.Stem + extension, path, input.ExpectedHash);
        }).ToArray();
        var document = await ReadEditorAsync(project, draft, token);
        var data = JsonSerializer.SerializeToUtf8Bytes(document);
        CheckDocument(data);
        var resume = progress ? await SongClipPortableCheckpoint.PrepareAsync(store, project, token, controller) : null;
        if (required && resume is null) throw new SongClipProgressUnavailableException();
        FileSource[] clips = [];
        if (resume is not null)
        {
            CheckDocument(resume.Metadata);
            clips = resume.Files.Select(pair => Source("progress/" + pair.Key, pair.Value, resume.Hashes[pair.Key])).ToArray();
            if (clips.Length != resume.CompletedScenes || clips.Length is < 1 or > MaxScenes ||
                clips.Any(clip => !SceneName(clip.Name))) throw new SongClipProgressUnavailableException();
        }
        if (media.Sum(item => item.Size) + clips.Sum(item => item.Size) + data.Length
            + (resume?.Metadata.Length ?? 0) > MaxTotal) throw new InvalidDataException(Error);
        return new Package(data, media, resume, clips, Origin(project, document, resume),
            document.Editor?.Versions.Any(version => version.Scenes.Count > 0) == true);

        static FileSource Source(string name, string path, string? expected)
        {
            SafeUpdatePath.RejectLinks(path);
            var size = new FileInfo(path).Length;
            if (size is <= 0 or > MaxMedia) throw new InvalidDataException(Error);
            return new FileSource(name, path, size, expected);
        }
    }
}
