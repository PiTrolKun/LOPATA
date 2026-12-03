using System.IO;
using Lopata.Updates;

namespace AIHub.Services;

internal static class QdrantStorageUpgrade
{
    // Called with the common data directory lease held and both server versions stopped.
    internal static Task PrepareAsync(QdrantOptions options, CancellationToken token) =>
        Task.Run(() => Prepare(options, token), token);

    private static void Prepare(QdrantOptions options, CancellationToken token)
    {
        var target = SafeUpdatePath.Resolve(options.DataDirectory, "v" + options.Package.Version);
        SafeUpdatePath.RejectLinks(target);
        if (Directory.Exists(target)) return;

        var original = SafeUpdatePath.Resolve(options.DataDirectory, "storage");
        var stage = SafeUpdatePath.Resolve(options.DataDirectory, ".upgrade-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            if (Directory.Exists(original))
                CopyDirectory(original, Path.Combine(stage, "storage"), token);
            foreach (var marker in Directory.EnumerateFiles(options.DataDirectory, "lopata_probe_*.pending"))
            {
                token.ThrowIfCancellationRequested();
                SafeUpdatePath.RejectLinks(marker);
                File.Copy(marker, Path.Combine(stage, Path.GetFileName(marker)));
            }
            token.ThrowIfCancellationRequested();
            Directory.Move(stage, target);
        }
        finally
        {
            if (Directory.Exists(stage))
            {
                SafeUpdatePath.RejectLinks(stage);
                Directory.Delete(stage, recursive: true);
            }
        }
    }

    private static void CopyDirectory(string source, string destination, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        SafeUpdatePath.RejectLinks(source);
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            token.ThrowIfCancellationRequested();
            SafeUpdatePath.RejectLinks(file);
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        }
        foreach (var directory in Directory.EnumerateDirectories(source))
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)), token);
    }
}
