using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.VideoEditor;

internal static class VideoParticleComponents
{
    internal const string Id = "runtime.video.effekseer";
    internal const string Revision = "170e";
    private static readonly ComponentManager Components = new();
    private static readonly PinnedTreeFile[] Files = ReadInventory();

    internal static bool IsInstalled => Components.GetStatus().Any(s => s.Entry.Id == Id && s.IsAvailable &&
        Files.All(file => File.Exists(Path.Combine(Components.GetInstallDirectory(s.Entry), file.Path))));

    internal static async Task InstallAsync(IProgress<ComponentDownloadProgress>? progress, CancellationToken token)
    {
        await Components.DownloadAndInstallAsync(Id, progress, token, forceReinstall: true);
        await VerifyAsync(token);
    }

    internal static async Task<string> VerifyAsync(CancellationToken token)
    {
        if (!IsInstalled) throw new InvalidOperationException("VideoEditor.ParticleRuntimeMissing");
        await ComponentLicenseGate.EnsureAsync([Id, "viewer.webview2", "nuget.Microsoft.Web.WebView2"], token);
        await WebView2ComponentAudit.VerifyAsync(token);
        var root = Components.GetInstallDirectory(ComponentCatalog.Find(Id)!);
        await RuntimeFileAudit.VerifyAsync(Id, root, Revision, Files, token);
        return root;
    }

    internal static IEnumerable<string> RuntimeFiles => Files.Select(f => f.Path);

    private static PinnedTreeFile[] ReadInventory()
    {
        using var source = typeof(VideoParticleComponents).Assembly.GetManifestResourceStream("AIHub.VideoParticleRuntimeManifest")
            ?? throw new InvalidOperationException("VideoEditor.ParticleRuntimeMissing");
        return JsonSerializer.Deserialize<PinnedTreeFile[]>(source)
            ?? throw new InvalidDataException("VideoEditor.ParticleRuntimeMissing");
    }
}
