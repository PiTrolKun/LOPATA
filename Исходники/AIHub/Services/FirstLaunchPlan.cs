using System.IO;
using AIHub.Models;
using AIHub.Services.Dictation;
using AIHub.Services.VideoEditor;

namespace AIHub.Services;

internal sealed record FirstLaunchOption(string Id, ResultKind? Direction, string[] Components, bool NeedsCore = false,
    bool Required = false, bool NeedsKitten = false);
internal sealed record FirstLaunchPart(string Id, string Name, string Source, long DownloadBytes, long InstalledBytes,
    string DownloadFolder, string InstallFolder, bool Available, long PartialBytes = 0, bool Estimated = false,
    ManagedModelArtifactCard? Card = null, bool SystemInstaller = false, FirstLaunchScenarioAsset? ScenarioAsset = null);

internal sealed class FirstLaunchJournal
{
    public string Phase { get; set; } = "folders";
    public ResultKind[] Directions { get; set; } = [];
    public string[] Packages { get; set; } = [];
    public bool DownloadEverything { get; set; }
    public ResultKind[]? DirectionsBeforeEverything { get; set; }
    public string[] ApprovedCatalogItems { get; set; } = [];
    public bool MadePackageSelection { get; set; }
}

internal static class FirstLaunchPlan
{
    internal const string Core = "core";
    internal const string IslandVoice = "IslandVoice";
    internal const string Kitten = "island-kitten-preparation";
    internal static readonly ResultKind[] Directions = Enum.GetValues<ResultKind>();

    private static readonly FirstLaunchOption[] Options =
    [
        new("MusicTools", ResultKind.Music, ["runtime.ffmpeg"]),
        new("MusicStems", ResultKind.Music, [MusicStemsCatalog.ModelId]),
        new("VideoTools", ResultKind.Video, ["runtime.ffmpeg", VideoGlTransitions.Id]),
        new("VideoEffects", ResultKind.Video, [VideoParticleComponents.Id]),
        new("ImageTools", ResultKind.Images, ["runtime.imagemagick"]),
        new("ImageVision", ResultKind.Images, ["model.vision.smolvlm2.q4km"]),
        new("DocumentTools", ResultKind.Documents, ["runtime.apache-tika"]),
        new("DocumentAssistant", ResultKind.Documents, ["runtime.apache-tika"], true),
        new("CodingTools", ResultKind.Code, ["runtime.onec.bsl-ls"]),
        new("CodingAssistant", ResultKind.Code, [], true)
    ];

    internal static IReadOnlyList<FirstLaunchOption> RecommendForStartup(IEnumerable<ResultKind> directions,
        ComputerPassport? passport, ComponentManager manager)
    {
        var gpus = passport?.Gpus ?? [];
        var compute = gpus.Any(gpu => gpu.Name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase))
            ? HardwareInventoryCache.ComputeMajors(gpus, ComponentAudit.Enabled, NvidiaDriverCapabilities.ReadComputeMajors)
            : [];
        var available = manager.GetStatus().Where(item => item.IsSelfAvailable).Select(item => item.Entry.Id).ToHashSet();
        return [
            new("BasePython", null, PythonComponents(gpus, compute), Required: true),
            new("BaseUtilities", null, UtilityComponents(available), Required: true),
            new(IslandVoice, null, [DictationComponents.ModelId, HardwareRuntimeCatalog.PythonCpuId], NeedsKitten: true),
            .. Recommend(directions, passport)
        ];
    }

    internal static string[] PythonComponents(IEnumerable<GpuPassport> gpus, IReadOnlyList<int> compute) =>
        HardwareRuntimeCatalog.RequiredComponents(gpus, compute)
            .Where(id => id.StartsWith("runtime.python.", StringComparison.Ordinal)
                && (compute.Count > 0 || id is not (HardwareRuntimeCatalog.PythonCudaId or HardwareRuntimeCatalog.PythonCuda128Id)))
            .ToArray();

    internal static string[] UtilityComponents(IReadOnlySet<string> installed) =>
    [
        "runtime.ffmpeg", "runtime.imagemagick", "runtime.apache-tika", "runtime.onec.bsl-ls", "runtime.libreoffice",
        VideoGlTransitions.Id, VideoParticleComponents.Id, "viewer.libvlc", "viewer.avalonedit",
        .. (installed.Contains("viewer.webview2")
            ? new[] { "viewer.pdfjs", "viewer.epubjs", "viewer.openseadragon", "viewer.babylon" } : []),
        .. (installed.Contains("runtime.tesseract") ? new[] { "language.tesseract.eng", "language.tesseract.rus" } : [])
    ];

    internal static bool SupportsCore(ComputerPassport? passport) => passport is not null &&
        (passport.Gpus.Any(gpu => gpu.VramGb >= 8) || passport.RamTotalGb >= 16);

    internal static IEnumerable<FirstLaunchOption> Recommend(IEnumerable<ResultKind> directions, ComputerPassport? passport)
    {
        var selected = directions.ToHashSet();
        return Options.Where(option => option.Direction is { } direction && selected.Contains(direction) && (option.Id switch
        {
            "MusicStems" => passport?.RamTotalGb >= 8,
            "ImageVision" => passport?.Gpus.Any(gpu => gpu.VramGb >= 4) == true || passport?.RamTotalGb >= 12,
            _ => !option.NeedsCore || SupportsCore(passport)
        })).OrderBy(option => option.Direction)
            .ThenByDescending(option => option.NeedsCore || option.Id is "MusicStems" or "ImageVision");
    }

    internal static Dictionary<string, FirstLaunchPart> Inspect(ComponentManager manager, CoreModelManager core,
        StorageSettings settings, IEnumerable<FirstLaunchOption> options)
    {
        var selected = options.ToArray();
        var components = ComponentCatalog.ResolveDependencies(selected.SelectMany(option => option.Components).Distinct());
        var statuses = manager.GetStatus().ToDictionary(item => item.Entry.Id);
        var parts = new Dictionary<string, FirstLaunchPart>(StringComparer.Ordinal);
        foreach (var component in components)
        {
            var status = statuses.GetValueOrDefault(component.Id);
            parts.Add(component.Id, InspectComponent(manager, component, status));
        }
        if (selected.Any(option => option.NeedsCore))
        {
            var result = core.Check(settings);
            var root = result.ModelsRoot ?? settings.Models.Locations.First().Path;
            parts.Add(Core, new(Core, CoreModelManager.CoreModelDisplayName, "huggingface.co",
                CoreModelManager.CoreModelTotalBytes, CoreModelManager.CoreModelTotalBytes, root, root,
                result.Availability == CoreModelAvailability.Installed,
                result.PartialPath is { } path && File.Exists(path) ? new FileInfo(path).Length : 0));
        }
        if (selected.Any(option => option.NeedsKitten))
            parts.Add(Kitten, InspectKitten(settings.Models.Locations.First().Path));
        return parts;
    }

    internal static IEnumerable<string> PartIds(FirstLaunchOption option) =>
        ComponentCatalog.ResolveDependencies(option.Components).Select(item => item.Id)
            .Concat(option.NeedsCore ? [Core] : []).Concat(option.NeedsKitten ? [Kitten] : []);

    internal static FirstLaunchPart InspectComponent(ComponentManager manager, ComponentCatalogEntry component,
        ComponentStatusSnapshot? status)
    {
        var paths = manager.GetAcquisitionPaths(component);
        var system = component.DeliveryKind == ComponentDeliveryKinds.SystemInstaller;
        var ready = component.IsBuiltIn || status?.IsSelfAvailable == true
            || system && status?.Record.Status == ComponentInstallStatuses.NeedsVerification && File.Exists(status.Record.DownloadPath);
        return new(component.Id, component.Name, Host(component.DownloadUrl, component.Source), component.DownloadSizeBytes,
            component.InstalledSizeBytes, paths.Download, paths.Install, ready, paths.PartialBytes, SystemInstaller: system);
    }

    internal static VideoModelNeed KittenNeed() => new("speech", [VideoNarratorCatalog.KittenMini]);

    internal static FirstLaunchPart InspectKitten(string root)
    {
        var library = new ManagedModelLibraryStore();
        var cards = VideoModelPreparation.Cards(root, KittenNeed());
        var inspected = cards.Select(card => InspectManaged(card, library)).ToArray();
        var runtime = cards.Single(card => card.ModelArtifactId.StartsWith("video-narrator-runtime-", StringComparison.Ordinal));
        var filesReady = IslandKittenVoice.IsPrepared(library);
        var expanded = library.Load(runtime.ModelArtifactId) is { } current &&
            Directory.Exists(VideoNarratorRuntime.DirectoryFor(current));
        return new(Kitten, VideoNarratorCatalog.Get(VideoNarratorCatalog.KittenMini).Name, "Hugging Face · PyPI",
            inspected.Sum(part => part.DownloadBytes), inspected.Sum(part => part.InstalledBytes) + runtime.TotalBytes * 2,
            root, root, filesReady && expanded, inspected.Sum(part => part.PartialBytes), Estimated: true);
    }

    internal static FirstLaunchPart InspectManaged(ManagedModelArtifactCard expected, ManagedModelLibraryStore library)
    {
        var existing = library.Load(expected.ModelArtifactId);
        var card = VideoNarratorCatalog.MatchesPin(existing, expected) && Directory.Exists(existing!.InstallDirectory)
            ? existing : library.Addresses.Resolve(expected);
        var local = 0L;
        var allPresent = true;
        var required = card.Files.Where(file => file.IsRequired).ToArray();
        foreach (var file in required)
        {
            var path = RuntimeFileAudit.Contained(card.InstallDirectory, file.RelativePath);
            var info = new FileInfo(path);
            var present = info.Exists && info.Length == file.SizeBytes;
            allPresent &= present;
            local += present ? file.SizeBytes : SegmentedModelFileDownloader.GetPartialStoredBytes(path, file.SizeBytes);
        }
        var size = required.Sum(file => file.SizeBytes);
        return new(card.ModelArtifactId, card.DisplayName, Host(card.SourcePage, card.Provider), size,
            size, card.InstallDirectory, card.InstallDirectory,
            allPresent && card.Status is ManagedModelStatuses.Installed or ManagedModelStatuses.InUse,
            local, Card: card);
    }

    internal static long Remaining(FirstLaunchPart part) => part.Available ? 0
        : Math.Max(0, part.DownloadBytes - part.PartialBytes);

    internal static void RequireSpace(IEnumerable<FirstLaunchPart> parts)
    {
        var usage = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in parts.Where(part => !part.Available))
        {
            Add(part.DownloadFolder, Remaining(part));
            if (part.Id == Kitten) Add(part.InstallFolder, part.InstalledBytes - part.DownloadBytes);
            else if (part.ScenarioAsset is { } scenario) Add(part.InstallFolder, scenario.ExtraSpace);
            else if (part.Id.StartsWith(FirstLaunchFullCatalog.EngineSetPrefix, StringComparison.Ordinal))
                Add(part.InstallFolder, part.InstalledBytes + Remaining(part) + 64L * 1024 * 1024);
            else if (part.Id is not (Core or FirstLaunchFullCatalog.Reranker) && part.Card is null && !part.SystemInstaller)
                Add(part.InstallFolder, part.InstalledBytes);
        }
        foreach (var (root, bytes) in usage)
        {
            var drive = new DriveInfo(root);
            var available = drive.IsReady ? drive.AvailableFreeSpace : 0;
            if (!drive.IsReady || available < bytes)
                throw new WorkspaceCapacityException(WorkspaceCapacityLimit.Disk, root, bytes, available);
        }

        void Add(string path, long bytes)
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path))!;
            usage[root] = checked(usage.GetValueOrDefault(root) + bytes);
        }
    }

    internal static string DefaultModelPath()
    {
        foreach (var drive in DriveInfo.GetDrives().Where(drive => drive.DriveType == DriveType.Fixed && drive.IsReady &&
                 !string.Equals(drive.Name.TrimEnd('\\'), "C:", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(drive => drive.AvailableFreeSpace))
        {
            var root = Path.Combine(drive.RootDirectory.FullName, "LOPATA", "Models");
            try
            {
                var existing = new DirectoryInfo(root);
                while (!existing.Exists && existing.Parent is { } parent) existing = parent;
                var rule = existing.GetAccessControl().GetAccessRules(true, true, typeof(System.Security.Principal.SecurityIdentifier));
                using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
                var principal = new System.Security.Principal.WindowsPrincipal(identity);
                var applicable = rule.OfType<System.Security.AccessControl.FileSystemAccessRule>()
                    .Where(item => item.IdentityReference is System.Security.Principal.SecurityIdentifier sid &&
                                   (identity.User == sid || principal.IsInRole(sid)) &&
                                   item.PropagationFlags != System.Security.AccessControl.PropagationFlags.InheritOnly)
                    .ToArray();
                var right = System.Security.AccessControl.FileSystemRights.CreateDirectories;
                if (applicable.Any(item => (item.FileSystemRights & right) != 0 &&
                      item.AccessControlType == System.Security.AccessControl.AccessControlType.Deny)) continue;
                if (applicable.Any(item => (item.FileSystemRights & right) != 0 &&
                      item.AccessControlType == System.Security.AccessControl.AccessControlType.Allow)) return root;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LOPATA", "Models");
    }

    internal static string DefaultResultPath(ResultKind kind) => kind switch
    {
        ResultKind.Music => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic, Environment.SpecialFolderOption.DoNotVerify),
        ResultKind.Video => Environment.GetFolderPath(Environment.SpecialFolder.MyVideos, Environment.SpecialFolderOption.DoNotVerify),
        ResultKind.Images => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify),
        ResultKind.Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments, Environment.SpecialFolderOption.DoNotVerify),
        ResultKind.Code => Path.Combine(DefaultResultPath(ResultKind.Documents), "Проекты ЛОПАТЫ"),
        ResultKind.ThreeD => Path.Combine(DefaultResultPath(ResultKind.Documents), "3D"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    private static string Host(string url, string fallback) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && !string.IsNullOrEmpty(uri.Host) ? uri.Host : fallback;
}
