using System.IO;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>One-time migration on a healthy installed update, with resumable, per-file retirement.</summary>
internal static partial class RetiredMusicAceCleanup
{
    internal sealed record Result(bool Complete, int Migrated, int Failed, long Bytes, int Preserved);

    internal static async Task<Result?> RunAsync(ManagedModelLibraryStore store, string appData,
        IReadOnlyList<string> roots, bool updated, Func<(int Migrated, int Failed)> migrateProjects,
        IModelUsageGuard guard, CancellationToken token,
        Func<string, IReadOnlyList<ManagedModelArtifactCard>>? catalog = null)
    {
        token.ThrowIfCancellationRequested();
        var marker = SafeUpdatePath.Resolve(appData, "Music/ace15-xl-to-flash-v1.json");
        if (File.Exists(marker))
        {
            if (ModelStorageAddresses.ReadDocument<Result>(marker).Complete) return null;
        }
        else
        {
            if (!updated) return null;
            ModelStorageAddresses.WriteDocument(marker, new Result(false, 0, 0, 0, 0));
        }

        // This is independent of model ownership. A user may already have uninstalled XL.
        var (migrated, failed) = migrateProjects();
        long bytes = 0;
        var preserved = 0;
        Result Pending() => new(false, migrated, failed, bytes, preserved);
        bool Busy() => File.Exists(store.Addresses.JournalPath) || MusicAceCatalog.Components.Any(guard.IsActive);
        token.ThrowIfCancellationRequested();
        if (failed != 0 || Busy()) return Pending();

        var removal = new ManagedModelRemovalService(store, guard);
        var ownsCache = false;
        foreach (var id in MusicAceCatalog.Components)
        {
            token.ThrowIfCancellationRequested();
            var registered = store.Load(id);
            if (registered is null) continue;
            if (registered.Status is ManagedModelStatuses.InUse or ManagedModelStatuses.Downloading || Busy())
                return Pending();
            var root = roots.FirstOrDefault(path => Path.IsPathFullyQualified(path)
                && ManagedModelPathIdentity.SameDirectory(path, registered.ModelsRoot));
            if (root is null) { preserved++; continue; }
            var known = (catalog ?? MusicAceCatalog.PinnedCards)(root).Single(card => card.ModelArtifactId == id);
            if (!Matches(registered, known)) { preserved++; continue; }
            if (!Directory.Exists(root)) return Pending();
            ownsCache = true;

            var confirmed = new List<ManagedModelRemovalFile>();
            var relative = new List<string>();
            foreach (var file in known.Files)
            {
                token.ThrowIfCancellationRequested();
                var path = SafeUpdatePath.Resolve(known.InstallDirectory, file.RelativePath);
                var info = new FileInfo(path);
                if (!info.Exists) continue;
                if (Busy()) return Pending();
                var observed = new ManagedModelRemovalFile(path, info.Length, info.LastWriteTimeUtc.Ticks);
                if (info.Length != file.SizeBytes || !await UpdatePlanner.MatchesAsync(path, file.SizeBytes, file.Sha256, token))
                {
                    preserved++;
                    continue;
                }
                confirmed.Add(observed);
                relative.Add(file.RelativePath);
            }

            token.ThrowIfCancellationRequested();
            if (confirmed.Count == 0) continue;
            if (Busy() || !Matches(store.Load(id), known)) return Pending();
            if (SharedDirectory(store, known.InstallDirectory, id)) { preserved++; continue; }
            // Only reviewed full files. A .part name alone is insufficient proof of ownership.
            bytes += removal.RemoveScenarioFiles(id, relative, includePartialFiles: false, reviewedFiles: confirmed).RemovedBytes;
        }

        if (ownsCache && preserved == 0)
        {
            if (Busy()) return Pending();
            var caches = await RemoveCachesAsync(store, appData, Busy, token);
            bytes += caches.Bytes;
            preserved += caches.Preserved;
            if (!caches.Complete) return Pending();
        }

        token.ThrowIfCancellationRequested();
        var result = new Result(true, migrated, failed, bytes, preserved);
        SafeUpdatePath.RejectLinks(marker);
        ModelStorageAddresses.WriteDocument(marker, result);
        return result;
    }

    private static bool Matches(ManagedModelArtifactCard? card, ManagedModelArtifactCard expected) =>
        card is { IsManaged: true, CanRemoveFiles: true, IsPinned: false, IsSystem: false }
        && card.ModelArtifactId == expected.ModelArtifactId && card.Origin == ManagedModelOrigins.PredefinedScenario
        && card.Status is not (ManagedModelStatuses.InUse or ManagedModelStatuses.Downloading or ManagedModelStatuses.External)
        && card.Revision == expected.Revision && card.RepositoryId == expected.RepositoryId
        && card.Consumers.All(c => c.Id == ScenarioNavigationCatalog.Music)
        && Path.IsPathFullyQualified(card.InstallDirectory) && Path.IsPathFullyQualified(card.ModelsRoot)
        && ManagedModelPathIdentity.SameDirectory(card.ModelsRoot, expected.ModelsRoot)
        && ManagedModelPathIdentity.SameDirectory(card.InstallDirectory, expected.InstallDirectory)
        && card.Files.Count == expected.Files.Count && expected.Files.All(file => card.Files.Any(actual =>
            actual.RelativePath == file.RelativePath && actual.SizeBytes == file.SizeBytes
            && string.Equals(actual.Sha256, file.Sha256, StringComparison.OrdinalIgnoreCase)));

    private static bool SharedDirectory(ManagedModelLibraryStore store, string directory, string? owner) =>
        store.LoadAll().Any(card => card.ModelArtifactId != owner && Path.IsPathFullyQualified(card.InstallDirectory)
            && (ManagedModelPathIdentity.SameDirectory(directory, card.InstallDirectory)
                || ModelStorageAddresses.IsBelow(directory, card.InstallDirectory)
                || card.Files.Any(file => ModelStorageAddresses.IsBelow(directory,
                    Path.Combine(card.InstallDirectory, file.RelativePath)))));
}
