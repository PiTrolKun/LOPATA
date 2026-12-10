using System.IO;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services.SongClip;

internal static class RetiredGlitchframeCleanup
{
    internal static async Task<long> RunAsync(ManagedModelLibraryStore library, string appData,
        IModelUsageGuard guard, CancellationToken token)
    {
        const string id = GlitchframeComponents.RetiredSourceId;
        if (guard.IsActive(id)) return 0;
        var registered = library.Load(id);
        var known = GlitchframeComponents.RetiredSource(registered?.ModelsRoot ?? appData);
        var runtime = SafeUpdatePath.Resolve(appData, "SongClip/Runtime/source/" + known.Revision);
        var ownsArchive = registered is not null && MatchesRegistration(registered, known);
        if (registered is not null && !ownsArchive) return 0;
        if (!Directory.Exists(runtime) && (!ownsArchive || !Directory.Exists(known.InstallDirectory))) return 0;

        var pinned = known.Files.Single();
        var archive = RuntimeFileAudit.Contained(known.InstallDirectory, pinned.RelativePath);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (ownsArchive)
        {
            SafeUpdatePath.RejectLinks(known.InstallDirectory);
            paths.Add(archive);
            paths.UnionWith(SegmentedModelFileDownloader.GetPartialArtifactPaths(archive).Where(path => IsDownloadFile(archive, path)));
        }
        var extracted = GlitchframeComponents.Read<PinnedTreeFile[]>("SourceTree");
        foreach (var file in extracted) paths.Add(RuntimeFileAudit.Contained(runtime, file.Path));
        if (library.LoadAll().Any(card => card.ModelArtifactId != id && Path.IsPathFullyQualified(card.InstallDirectory)
            && card.Files.Any(file => paths.Contains(RuntimeFileAudit.Contained(card.InstallDirectory, file.RelativePath)))))
            return 0;

        long bytes = 0;
        if (ownsArchive)
        {
            var candidates = ManagedModelRemovalService.InspectScenarioFiles(known)
                .Where(file => paths.Contains(file.Path)).ToList();
            var full = candidates.Find(file => string.Equals(file.Path, archive, StringComparison.OrdinalIgnoreCase));
            if (full is not null && !await UpdatePlanner.MatchesAsync(archive, pinned.SizeBytes, pinned.Sha256, token))
            {
                candidates.Remove(full);
                LogChanged();
            }
            token.ThrowIfCancellationRequested();
            var latest = library.Load(id);
            if (candidates.Count > 0 && latest is not null && MatchesRegistration(latest, known))
                bytes += new ManagedModelRemovalService(library, guard)
                    .RemoveScenarioFiles(id, [pinned.RelativePath], includePartialFiles: true, reviewedFiles: candidates).RemovedBytes;
        }

        foreach (var file in extracted)
        {
            token.ThrowIfCancellationRequested();
            var path = RuntimeFileAudit.Contained(runtime, file.Path);
            var info = new FileInfo(path);
            if (!info.Exists) continue;
            var write = info.LastWriteTimeUtc;
            if (!await UpdatePlanner.MatchesAsync(path, file.Size, file.Sha256, token))
            {
                LogChanged();
                continue;
            }
            if (guard.IsActive(id)) break;
            SafeUpdatePath.RejectLinks(path);
            info.Refresh();
            if (!info.Exists || info.Length != file.Size || info.LastWriteTimeUtc != write) continue;
            File.Delete(path);
            bytes += file.Size;
        }
        if (bytes > 0)
        {
            ComponentAudit.Invalidate(runtime);
            OwnedProcessRegistry.Log("song_clip_cleanup_complete", "SongClip",
                detail: bytes.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        return bytes;
    }

    private static bool MatchesRegistration(ManagedModelArtifactCard registered, ManagedModelArtifactCard known) =>
        registered.IsManaged && !registered.IsSystem && registered.Origin == ManagedModelOrigins.PredefinedScenario
        && registered.Status != ManagedModelStatuses.InUse
        && registered.Revision == known.Revision && registered.RepositoryId == known.RepositoryId
        && ManagedModelPathIdentity.SameDirectory(registered.InstallDirectory, known.InstallDirectory)
        && registered.Consumers.All(consumer => consumer.Id == "song_clip")
        && registered.Files is [var file] && known.Files is [var expected]
        && file.RelativePath == expected.RelativePath && file.SizeBytes == expected.SizeBytes
        && string.Equals(file.Sha256, expected.Sha256, StringComparison.OrdinalIgnoreCase);

    private static bool IsDownloadFile(string archive, string path)
    {
        var suffix = path[archive.Length..];
        const string segment = ".part.segment.";
        return suffix is ".part" or ".part.segments.json"
            || suffix.StartsWith(segment, StringComparison.Ordinal) && suffix.Length > segment.Length
                && suffix[segment.Length..].All(char.IsAsciiDigit);
    }

    private static void LogChanged() =>
        OwnedProcessRegistry.Log("song_clip_cleanup_file_changed", "SongClip");
}
