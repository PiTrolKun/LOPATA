using System.IO;
using System.Windows;
using AIHub.Controls;
using AIHub.Controls.VideoEditor;
using AIHub.Models;
using AIHub.Services.Books.Smart;
using AIHub.Services.ImageLayers;
using AIHub.Services.PhotoNarrator;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.VideoRepair;

internal sealed class VideoRepairComponents(string modelsRoot, int connections, Func<string, string> localize,
    ManagedModelLibraryStore? library = null)
{
    private const string Cv = LayerRasterRuntime.LicenseId;
    private const string Cpu = HardwareRuntimeCatalog.PythonCpuId;

    // Selection only decides whether to offer a download. It never certifies an
    // installation. Entry and actual use still run the regular component audit.
    internal bool NeedsDownload(bool lite, bool controlNet, bool expression) =>
        MissingSelectionFiles(VideoRepairCatalog.Cards(modelsRoot, lite, controlNet)) ||
        expression && (!File.Exists(LayerRasterRuntime.PortraitPython) ||
            !File.Exists(PhotoNarratorRuntime.FacePath(new ComponentManager())));

    internal static bool MissingSelectionFiles(IEnumerable<ManagedModelArtifactCard> cards) =>
        cards.Where(c => c.ModelArtifactId is "video-h3-models" or VideoRepairCatalog.ControlId ||
                    c.ModelArtifactId.StartsWith("video-h3lite-", StringComparison.Ordinal))
            .Any(c => c.Files.Any(f => f.IsRequired && !File.Exists(Path.Combine(c.InstallDirectory, f.RelativePath))));

    internal Task<bool> PrepareAsync(Window owner, bool lite, bool controlNet, CancellationToken token, bool expression = false)
    {
        using var operation = ComponentAudit.CaptureOperation();
        token.ThrowIfCancellationRequested();
        var cards = VideoRepairCatalog.Cards(modelsRoot, lite, controlNet);
        var names = cards.ToDictionary(c => c.ModelArtifactId, c => c.DisplayName);
        names[Cv] = "OpenCV";
        var lines = new List<string>();
        long missing = 0;
        void Describe(string name, long size, long needed)
        {
            missing += needed;
            var status = needed == 0 ? localize("Components.Status.Downloaded")
                : localize("Components.Download") + " " + ComponentCardViewModel.FormatBytes(needed);
            lines.Add($"{name} · {ComponentCardViewModel.FormatBytes(size)} · {status}");
        }
        foreach (var card in cards)
        {
            var needed = card.Files.Where(f => f.IsRequired).Sum(f =>
            {
                var path = Path.Combine(card.InstallDirectory, f.RelativePath);
                var file = new FileInfo(path);
                if (file.Exists) return file.Length == f.SizeBytes ? 0L : f.SizeBytes;
                return f.SizeBytes - Math.Clamp(SegmentedModelFileDownloader.GetStoredBytes(path, f.SizeBytes), 0, f.SizeBytes);
            });
            Describe(card.DisplayName, card.TotalBytes, needed);
        }
        var core = BookSmartRuntimeManifest.Artifacts(new("paddle", "alpha"))
            .Where(item => item.Name is "numpy" or "opencv-contrib-python" || item == PythonBootstrapArtifacts.Python)
            .ToArray();
        long Needed(PinnedPythonArtifact item)
        {
            var downloads = AppDataPaths.ComponentDownloadsDirectory;
            var cached = new FileInfo(Path.Combine(downloads, "ImageLayers", item.FileName));
            var shared = new FileInfo(Path.Combine(downloads, "BookSmart", "paddle", item.FileName));
            return (cached.Exists && cached.Length == item.Bytes) || (shared.Exists && shared.Length == item.Bytes) ? 0 : item.Bytes;
        }
        bool hasCv = File.Exists(LayerRasterRuntime.Python);
        Describe(names[Cv], core.Sum(item => item.Bytes), hasCv ? 0 : core.Sum(Needed));
        var manager = new ComponentManager();
        if (expression)
        {
            names[LayerRasterRuntime.PortraitLicenseId] = "MediaPipe";
            var wheels = LayerPortraitRuntimeManifest.Wheels;
            // The portrait interpreter reuses the OpenCV downloads. Count each
            // missing wheel once, even on a machine without either runtime.
            var extra = File.Exists(LayerRasterRuntime.PortraitPython) ? 0 : wheels.Sum(Needed) + (hasCv ? core.Sum(Needed) : 0);
            Describe("MediaPipe", core.Concat(wheels).Sum(item => item.Bytes), extra);
            var face = PhotoNarratorRuntime.Face;
            names[face.Id] = face.Name;
            var info = new FileInfo(PhotoNarratorRuntime.FacePath(manager));
            Describe(face.Name, face.DownloadSizeBytes,
                info.Exists && info.Length == face.DownloadSizeBytes ? 0 : face.DownloadSizeBytes);
        }
        foreach (var entry in MissingSupport(manager))
        {
            names[entry.Id] = entry.Name;
            Describe(entry.Name, entry.DownloadSizeBytes, entry.DownloadSizeBytes);
        }
        var title = (lite ? "H3 Lite" : "H3") + (controlNet ? " + ControlNet" : "");
        var header = missing == 0 ? localize("Components.Status.Downloaded")
            : $"{localize("Components.Download")} · {ComponentCardViewModel.FormatBytes(missing)}";
        lines.Insert(0, header + " · FFmpeg / FFprobe");
        var window = new VideoPreparationWindow(owner, localize, title,
            (download, progress, ct) => EnsureAsync(lite, controlNet, download, progress, ct, expression),
            token, string.Join("\n", lines), names);
        return Task.FromResult(BackgroundUserDecision.ShowDialog(window, owner, token) == true);
    }

    private static IEnumerable<ComponentCatalogEntry> MissingSupport(ComponentManager manager)
    {
        var status = manager.GetStatus();
        var msvc = status.Single(s => s.Entry.Id == HardwareRuntimeCatalog.LlamaCpuId);
        if (!msvc.IsAvailable) yield return msvc.Entry;
        if (!status.Any(s => s.IsAvailable && s.Entry.Id is Cpu or HardwareRuntimeCatalog.PythonCudaId
            or HardwareRuntimeCatalog.PythonCuda128Id or HardwareRuntimeCatalog.PythonRocmId or HardwareRuntimeCatalog.PythonXpuId))
            yield return status.Single(s => s.Entry.Id == Cpu).Entry;
    }

    // Both the standard modal and the approved headless plan use the same path.
    // A check never acquires a missing component or silently changes the profile.
    internal Task<bool> EnsureAsync(bool lite, bool controlNet, bool download, IProgress<ManagedModelDownloadProgress> progress,
        CancellationToken token, bool expression = false) => Task.Run(async () =>
    {
        using var operation = ComponentAudit.CaptureOperation();
        void Report(string text) => progress.Report(new("", text, 0, 0, 0, "checking"));
        using var logging = ComponentAudit.CaptureLog(Report);
        var cards = VideoRepairCatalog.Cards(modelsRoot, lite, controlNet);
        await VideoRepairCatalog.VerifyToolsAsync(true, token);
        await VideoRuntime.PrepareAsync(token);
        var manager = new ComponentManager();
        foreach (var entry in MissingSupport(manager))
        {
            if (!download) return false;
            var hardware = new Progress<ComponentDownloadProgress>(p =>
                progress.Report(new(p.ComponentId, "", p.DownloadedBytes, p.TotalBytes, p.BytesPerSecond, p.Stage)));
            if (!(await manager.DownloadAndInstallAsync(entry.Id, hardware, token)).IsAvailable) return false;
        }
        if (!await LayerRasterRuntime.PrepareAsync(download, progress, token)) return false;
        if (expression)
        {
            try { await PhotoNarratorRuntime.PrepareImagesAsync(download, token, progress); }
            catch (PhotoNarratorComponentsRequiredException) when (!download) { return false; }
        }
        using var preparation = new VideoH3Preparation(modelsRoot, library, cards: cards) { ParallelConnections = connections };
        if (!await preparation.PrepareAsync(download, progress, token)) return false;
        if (download && !await LayerRasterRuntime.PrepareAsync(false, progress, token)) return false;
        // The launch check uses the managed verification IDs for the first-use
        // audit after download and prepares pinned trees without starting H3.
        await EnvironmentAsync(lite, cards, Report, token);
        token.ThrowIfCancellationRequested();
        return true;
    }, token);

    private Task<VideoH3Environment> EnvironmentAsync(bool lite, ManagedModelArtifactCard[] cards,
        Action<string> log, CancellationToken token) =>
        VideoH3Runtime.PrepareAsync(modelsRoot, connections, token, log, library, lite: lite, requireReliableGpuProbe: true,
            profile: cards, maintenanceComfy: true, editing: true);

    internal Task<VideoRepairRuntime> RuntimeAsync(bool lite, bool controlNet, Action<string> log, CancellationToken token,
        bool expression = false)
        => Task.Run(async () =>
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var logging = ComponentAudit.CaptureLog(log);
        await SharedAsync(true, token);
        VideoRepairPortrait? portrait = null;
        if (expression)
        {
            await PhotoNarratorRuntime.PrepareImagesAsync(false, token);
            portrait = new(Path.Combine(Path.GetDirectoryName(LayerRasterRuntime.PortraitPython)!, "Lib", "site-packages"),
                PhotoNarratorRuntime.FacePath(new ComponentManager()));
        }
        var cards = VideoRepairCatalog.Cards(modelsRoot, lite, controlNet);
        return new VideoRepairRuntime(await EnvironmentAsync(lite, cards, log, token), lite, portrait);
    }, token);

    private static async Task SharedAsync(bool h3, CancellationToken token)
    {
        await VideoRepairCatalog.VerifyToolsAsync(h3, token);
        await VideoRuntime.PrepareAsync(token);
        if (!await LayerRasterRuntime.PrepareAsync(false, null, token)) throw new IOException("ImageLayers.Components");
    }

    internal Task<VideoRepairMedia> MediaAsync(Action<string> log, CancellationToken token) => Task.Run(async () =>
    {
        using var operation = ComponentAudit.CaptureOperation();
        using var logging = ComponentAudit.CaptureLog(log);
        await SharedAsync(false, token);
        var libraries = ModelStorageAddresses.Current.Resolve(VideoH3RuntimeCatalog.Card(modelsRoot));
        var upgrade = ModelStorageAddresses.Current.Resolve(VideoH3RuntimeCatalog.Card(modelsRoot, maintenance: true));
        await ComponentLicenseGate.EnsureAsync([libraries.ModelArtifactId, upgrade.ModelArtifactId], token);
        using var preparation = new VideoH3Preparation(modelsRoot, library, cards: [libraries, upgrade]);
        if (!await preparation.PrepareAsync(false, null, token)) throw new IOException("VideoPrep.H3FilesRequired");
        return new VideoRepairMedia(await VideoH3Runtime.PrepareSharedLibrariesAsync(libraries, token, log, upgrade));
    }, token);
}
