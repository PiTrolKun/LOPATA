using System.IO;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipProjectArchive
{
    // A changed identity invalidates the existing director's input hash. Copy just the
    // draft inputs to a new project and leave the original script and renders intact.
    internal Task<SongClipProject> CopyCastAsync(SongClipProject original, SongClipReference[] pictures,
        string title, CancellationToken token)
    {
        var draft = Draft.From(original) with { References = pictures, Name = title, NewDirection = true };
        draft.Check();
        return Task.Run(async () =>
        {
            using var settings = ManagedWorkStorage.Current.PinSettings();
            var input = draft.Inputs().Select(source =>
            {
                var path = store.Resolve(draft.Id, source.LogicalName);
                SafeUpdatePath.RejectLinks(path);
                source.CheckExtension(Path.GetExtension(path).ToLowerInvariant());
                var size = new FileInfo(path).Length;
                if (size is <= 0 or > MaxMedia) throw new InvalidDataException(Error);
                return (source, path, size);
            }).ToArray();
            var id = Guid.NewGuid().ToString("N");
            var copy = draft.Restore(id);
            var destination = store.Folder(id);
            var parent = Path.GetDirectoryName(destination)!;
            var suffix = Guid.NewGuid().ToString("N");
            var scratch = Path.Combine(parent, ".import-" + suffix);
            SafeUpdatePath.RejectLinks(destination);
            SafeUpdatePath.RejectLinks(scratch);
            if (Directory.Exists(destination) || Directory.Exists(scratch)) throw new IOException(Error);
            using var capacity = store.ReserveArchive(parent, input.Sum(x => x.size));
            var staging = new SongClipStore(scratch);
            var folder = staging.Folder(id);
            Directory.CreateDirectory(scratch);
            try
            {
                var links = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var (source, path, size) in input)
                {
                    var physical = source.Linked ? $"attachments/{Guid.NewGuid():N}{Path.GetExtension(path)}" : source.LogicalName;
                    var target = SafeUpdatePath.Resolve(folder, physical);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    await using var file = File.OpenRead(path);
                    await using var writer = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    var hash = await TransferAsync(physical, file, writer, size, token);
                    if (source.ExpectedHash is { } expected && hash != expected) throw new InvalidDataException(Error);
                    if (source.Linked) links.Add(source.LogicalName, physical);
                    if (source.LogicalName == draft.Song) copy.ImportedSongSha256 = hash;
                }
                Relink(folder, folder, links);
                staging.Save(copy);
                Relink(folder, destination, links);
                token.ThrowIfCancellationRequested();
                SafeUpdatePath.RejectLinks(folder);
                SafeUpdatePath.RejectLinks(destination);
                Directory.Move(folder, destination);
                return copy;
            }
            finally { SongClipStore.RemoveArchiveStage(parent, suffix); }
        }, token);
    }
}
