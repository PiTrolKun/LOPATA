using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.VideoPreparation;

internal static class VideoH3RuntimeCatalog
{
    internal const string Id = "video-h3-runtime-libraries";
    internal const string MaintenanceId = "video-h3-runtime-comfy-047";
    internal const string MaintenanceResource = "AIHub.VideoH3Comfy047Manifest";
    internal static bool UsesMaintenanceComfy => EngineSetSelection.ActiveId == NativeRuntimeReleasePolicy.MaintenanceSet;
    internal sealed record Manifest(string Revision, ManagedModelArtifactFile[] Files, PinnedTreeFile[] Library,
        Dictionary<string, PinnedTreeFile[]> Trees, Dictionary<string, string> Folders);
    internal sealed record ComfyUpgrade(string Revision, VideoH3Catalog.Part Source, PinnedTreeFile[] SourceTree,
        ManagedModelArtifactFile[] Files, string[] ReplacedWheels, string[] RemovedFiles, PinnedTreeFile[] NewFiles);
    internal static Manifest Data { get; } = Read<Manifest>("AIHub.VideoH3RuntimeManifest");
    private static readonly Lazy<ComfyUpgrade> Upgrade = new(() => Read<ComfyUpgrade>(MaintenanceResource));
    internal static ComfyUpgrade Maintenance => Upgrade.Value;
    private static T Read<T>(string resource)
    {
        using var source = typeof(VideoH3RuntimeCatalog).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException("Missing pinned H3 runtime.");
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        return JsonSerializer.Deserialize<T>(gzip) ?? throw new InvalidDataException("Missing pinned H3 runtime.");
    }
    internal static ManagedModelArtifactCard Card(string modelsRoot, bool maintenance = false) => new()
    {
        ModelArtifactId = maintenance ? MaintenanceId : Id,
        DisplayName = maintenance ? "H3 · ComfyUI 0.47.0 Python libraries" : "H3 · ComfyUI Python libraries",
        Family = "MiniMax H3", Role = ManagedModelRoles.Tool, Provider = "PyPI", RepositoryId = "Comfy-Org/ComfyUI",
        Revision = maintenance ? Maintenance.Revision : Data.Revision, Format = "Pinned Windows CPython 3.12 wheels",
        License = "Apache-2.0; MIT; BSD; upstream notices", SourcePage = "https://github.com/Comfy-Org/ComfyUI",
        ModelsRoot = modelsRoot, InstallDirectory = Path.Combine(modelsRoot, "Video", "H3",
            maintenance ? MaintenanceId : Id, maintenance ? Maintenance.Revision : Data.Revision),
        IsManaged = true, IsPinned = true, CanRemoveFiles = false, Origin = ManagedModelOrigins.PredefinedScenario,
        Files = (maintenance ? Maintenance.Files : Data.Files).ToList(),
        Consumers = [new() { Id = "video_generation", DisplayName = "MiniMax H3", Kind = "scenario" }]
    };
}
