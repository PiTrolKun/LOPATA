using System.IO;
using AIHub.Models;

namespace AIHub.Services.VideoPreparation;

internal sealed record VideoH3Environment(ManagedPythonSelection Python, string Libraries, string Comfy, string Timeline,
    string Upscaler, string Spectrum, string Turbo, IReadOnlyList<ManagedModelArtifactCard> Cards, string? ClipProj = null,
    string? KjNodes = null);

/// <summary>Isolated, immutable source/wheel trees. Shared runtimes and downloaded originals are never edited.</summary>
internal static class VideoH3Runtime
{
    private static readonly SemaphoreSlim Gate = new(1);
    internal static string RuntimeRoot => Path.Combine(AppDataPaths.BaseDirectory, "VideoPreparation", "H3", VideoH3RuntimeCatalog.Data.Revision);

    internal static async Task<string> PrepareSharedLibrariesAsync(ManagedModelArtifactCard libraries, CancellationToken token,
        Action<string> log, ManagedModelArtifactCard? upgradeLibraries = null)
    {
        await Gate.WaitAsync(token);
        try { await LibrariesAsync(libraries, upgradeLibraries, token, log); }
        finally { Gate.Release(); }
        return Path.Combine(RuntimeRoot, "libraries", (upgradeLibraries ?? libraries).Revision, "Lib", "site-packages");
    }

    private static Task LibrariesAsync(ManagedModelArtifactCard libraries, ManagedModelArtifactCard? upgradeLibraries,
        CancellationToken token, Action<string> log)
    {
        if (upgradeLibraries is null)
            return Tree(RuntimeRoot, libraries, "libraries", VideoH3RuntimeCatalog.Data.Library, true, token, log);
        var upgrade = VideoH3RuntimeCatalog.Maintenance;
        var removed = upgrade.RemovedFiles.ToHashSet(StringComparer.Ordinal);
        var inventory = VideoH3RuntimeCatalog.Data.Library.Where(f => !removed.Contains(f.Path)).Concat(upgrade.NewFiles).ToArray();
        return Tree(RuntimeRoot, upgradeLibraries, "libraries", inventory, true, token, log, libraries, upgrade.ReplacedWheels);
    }

    internal static async Task<VideoH3Environment> PrepareAsync(string modelsRoot, int connections, CancellationToken token, Action<string> log, ManagedModelLibraryStore? library = null, bool lite = false, bool requireReliableGpuProbe = false, IReadOnlyList<ManagedModelArtifactCard>? profile = null, string device = "auto", bool deno = false, bool maintenanceComfy = false, bool editing = false)
    {
        using var operation = ComponentAudit.CaptureOperation(); using var auditLog = ComponentAudit.CaptureLog(log);
        var cards = profile?.Where(c => c.ModelArtifactId != VideoH3RuntimeCatalog.Id).ToList()
            ?? VideoH3Catalog.RuntimeCards(modelsRoot, maintenanceComfy, lite).ToList();
        var libraries = VideoH3RuntimeCatalog.Card(modelsRoot);
        if (profile is not null) cards.Add(libraries);
        var upgradeLibraries = maintenanceComfy ? cards.Single(c => c.ModelArtifactId == VideoH3RuntimeCatalog.MaintenanceId) : null;
        if (lite && deno && !cards.Any(card => card.ModelArtifactId == "video-h3-upscale-model"))
            cards.Add(VideoH3DenoProfile.LatentCard(modelsRoot));
        await ComponentLicenseGate.EnsureAsync(cards.Select(c => c.ModelArtifactId).ToArray(), token);
        var store = library ?? new ManagedModelLibraryStore();
        using var downloads = new ManagedModelAcquisitionService(store) { MaximumParallelConnections = connections };
        foreach (var c in cards)
        {
            store.Upsert(c); log("[Prepare] " + c.DisplayName);
            var checkedCard = await downloads.VerifyAsync(c.ModelArtifactId, null, token);
            if (!editing && !SongClip.ClipStand.IsRunning && checkedCard.Status != ManagedModelStatuses.Installed && c.ModelArtifactId == VideoH3RuntimeCatalog.Id)
                checkedCard = await downloads.DownloadAsync(c.ModelArtifactId, new InlineProgress(p => log($"[Download] {p.FileName} {p.DownloadedBytes}/{p.TotalBytes}")), token);
            if (checkedCard.Status != ManagedModelStatuses.Installed) throw new IOException("VideoPrep.H3FilesRequired");
        }
        // Acquisition does not stand in for the first use audit of a new installation.
        foreach (var c in cards.Where(c => c.ModelArtifactId.EndsWith("-models", StringComparison.Ordinal) || c.ModelArtifactId.EndsWith("-model", StringComparison.Ordinal) || lite && c.ModelArtifactId.StartsWith("video-h3lite-", StringComparison.Ordinal) && c.ModelArtifactId != "video-h3lite-source-clipproj"))
            // Editing is offline. Reuse the managed verification identity above, including the first-use
            // check after an installation, rather than hashing the same weights twice under different IDs.
            await RuntimeFileAudit.VerifyAsync(editing ? c.ModelArtifactId : "Video.H3.Launch." + c.ModelArtifactId, c.InstallDirectory, c.Revision,
                c.Files.Select(f => new PinnedTreeFile(f.RelativePath, f.SizeBytes, f.Sha256)).ToArray(), token, log);
        var python = await ManagedPythonRuntime.ResolveAsync(device, token, log: log, requireReliableGpuProbe: requireReliableGpuProbe);
        var root = RuntimeRoot;
        string? clipProj = null;
        await Gate.WaitAsync(token);
        try
        {
            await LibrariesAsync(libraries, upgradeLibraries, token, log);
            if (upgradeLibraries is not null)
            {
                var upgrade = VideoH3RuntimeCatalog.Maintenance;
                var source = cards.Single(c => c.ModelArtifactId == VideoH3Catalog.Comfy047Id);
                await Tree(root, source, source.ModelArtifactId, upgrade.SourceTree, false, token, log);
            }
            foreach (var c in cards.Where(c => VideoH3RuntimeCatalog.Data.Trees.ContainsKey(c.ModelArtifactId)))
                await Tree(root, c, c.ModelArtifactId, VideoH3RuntimeCatalog.Data.Trees[c.ModelArtifactId], false, token, log);
            if (lite)
            {
                var source = cards.Single(c => c.ModelArtifactId == "video-h3lite-source-clipproj");
                using var data = typeof(VideoH3Runtime).Assembly.GetManifestResourceStream("AIHub.VideoH3LiteSourceTree")!;
                var inventory = System.Text.Json.JsonSerializer.Deserialize<PinnedTreeFile[]>(data)!;
                await Tree(root, source, source.ModelArtifactId, inventory, false, token, log);
                clipProj = Path.Combine(root, source.ModelArtifactId, source.Revision, inventory[0].Path.Split('/')[0]);
            }
        }
        finally { Gate.Release(); }
        var kjNodes = cards.Any(c => c.ModelArtifactId == "video-h3-source-kjnodes") ? Source("kjnodes") : null;
        var comfy = maintenanceComfy
            ? Path.Combine(root, VideoH3Catalog.Comfy047Id, VideoH3RuntimeCatalog.Maintenance.Revision,
                VideoH3RuntimeCatalog.Maintenance.SourceTree[0].Path.Split('/')[0])
            : Source("comfy");
        return new(python, Path.Combine(root, "libraries", (upgradeLibraries ?? libraries).Revision, "Lib", "site-packages"), comfy,
            Source("timeline"), editing ? "" : Source("upscaler"), editing ? "" : Source("spectrum"),
            editing ? "" : Source("turbo"), cards, clipProj, kjNodes);

        string Source(string name)
        {
            var id = "video-h3-source-" + name;
            var folder = VideoH3RuntimeCatalog.Data.Folders.GetValueOrDefault(id)
                ?? VideoH3RuntimeCatalog.Data.Trees[id][0].Path.Split('/')[0];
            return Path.Combine(root, id, cards.Single(c => c.ModelArtifactId == id).Revision, folder);
        }
    }

    private static async Task Tree(string root, ManagedModelArtifactCard card, string name, PinnedTreeFile[] inventory,
        bool wheels, CancellationToken token, Action<string> log, ManagedModelArtifactCard? baseWheels = null,
        string[]? replacedWheels = null)
        {
            var target = Path.Combine(root, name, card.Revision);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!Directory.Exists(target))
            {
                var staging = target + "." + Guid.NewGuid().ToString("N") + ".installing";
                Directory.CreateDirectory(staging);
                try
                {
                    if (baseWheels is not null)
                        await Extract(baseWheels, baseWheels.Files.Where(f => !replacedWheels!.Contains(f.RelativePath)), staging);
                    await Extract(card, card.Files, staging);
                    await PinnedFileTreeVerifier.VerifyAsync(staging, inventory, token);
                    token.ThrowIfCancellationRequested(); Directory.Move(staging, target); ComponentAudit.Invalidate(target);
                }
                finally
                {
                    // The only recursive cleanup target is this freshly generated staging sibling.
                    if (Directory.Exists(staging)) Directory.Delete(staging, true);
                }
            }
            await PinnedFileTreeVerifier.VerifyAsync(target, inventory, token,
                pythonCacheQuarantineDirectory: Path.Combine(root, "BytecodeQuarantine", name, card.Revision),
                cacheQuarantined: _ => log("[Audit] Quarantined unverified Python bytecode; pinned sources remain fully checked."));

            async Task Extract(ManagedModelArtifactCard owner, IEnumerable<ManagedModelArtifactFile> files, string staging)
            {
                foreach (var f in files)
                {
                    token.ThrowIfCancellationRequested();
                    var input = Path.Combine(owner.InstallDirectory, f.RelativePath);
                    if (wheels || f.RelativePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        await PythonWheelExtractor.ExtractAsync(new(owner.ModelArtifactId, owner.Revision, f.RelativePath, f.SizeBytes, f.Sha256, new(f.SourceUrl)), input, staging, token, wheels);
                    else
                    {
                        var file = RuntimeFileAudit.Contained(staging, f.RelativePath);
                        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                        File.Copy(input, file);
                    }
                }
            }
        }
    private sealed class InlineProgress(Action<ManagedModelDownloadProgress> action) : IProgress<ManagedModelDownloadProgress>
    { public void Report(ManagedModelDownloadProgress value) => action(value); }
}
