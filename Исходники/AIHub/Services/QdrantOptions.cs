using System.IO;

namespace AIHub.Services;

public sealed record QdrantOptions
{
    public const string LicenseId = "backend.qdrant";
    private string? _installDirectory;
    internal QdrantPackage? PinnedPackage { get; init; }
    internal QdrantPackage Package => PinnedPackage ?? QdrantPackage.ForSet(EngineSetSelection.ActiveId);
    internal QdrantOptions Pin() => this with { PinnedPackage = Package };
    public string InstallDirectory
    {
        get => _installDirectory ?? Path.Combine(AppDataPaths.BackendsDirectory, "qdrant", Package.Version, "win-x64");
        init => _installDirectory = value;
    }
    public string DataDirectory { get; init; } = Path.Combine(AppDataPaths.BaseDirectory, "Memory", "Qdrant");
    public Action? ValidateStorage { get; init; }
    public string HelperExecutable { get; init; } = Path.ChangeExtension(typeof(QdrantOptions).Assembly.Location, ".exe");
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public string Executable => Path.Combine(InstallDirectory, "qdrant.exe");
    public string LogPath => Path.Combine(RuntimeDirectory, "qdrant.log");
    internal string RuntimeDirectory => Package == QdrantPackage.Previous
        ? DataDirectory
        : Path.Combine(DataDirectory, "v" + Package.Version);
}

internal sealed record QdrantPackage(string Version, long ArchiveBytes, string ArchiveSha256, string ExecutableSha256)
{
    internal static readonly QdrantPackage Previous = new("1.19.1", 29_671_153,
        "9b6f69bd85f6abed4bc13f943099f55c6ffd55f5dd90388635320d8fbb569eb0",
        "b5354e3c8f9d13d92294f38d4988d4ddedc04acaa2ce51f0a2d65b30e2d4cd69");
    internal static readonly QdrantPackage Maintenance = new("1.20.3", 32_497_528,
        "209ccb4f18e78d3b04f8b180658a6b9977261f4745a0f2bafc1425fe400c99b5",
        "656735954e88e07b75241e1b6534d7cac14ab7a588e11289858ef33f62d11b11");

    internal static QdrantPackage ForSet(string setId) =>
        setId == NativeRuntimeReleasePolicy.MaintenanceSet ? Maintenance : Previous;

    internal Uri DownloadUri => new($"https://github.com/qdrant/qdrant/releases/download/v{Version}/qdrant-x86_64-pc-windows-msvc.zip");
}
