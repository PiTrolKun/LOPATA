using System.IO;
using System.Security.Cryptography;

namespace AIHub.Services.SongClip;

// A process-local memory policy, independent of the sampling adapters in saved shot identities.
internal static class H3DenoMemory
{
    internal const string Launcher = "song_clip_deno_memory.py";
    internal const string UltraModule = "song_clip_deno_ultra_memory.py";

    internal static bool IsRenderer(string? worker) => worker is SongClipDeno.Worker or SongClipDeno.AcceleratedWorker
        or SongClipDeno.TurboWorker or SongClipDeno.SceneTurboWorker or SongClipDenoCodecOpsd.Worker or SongClipUltra.Worker;

    internal static async Task<string[]> LaunchAsync(string tools, string[] arguments, CancellationToken token)
    {
        var launcher = Pin(Launcher, "AIHub.SongClip.DenoMemory");
        // Both direct and preview launches put the renderer immediately before the request.
        PinnedTreeFile[] files = arguments is [.., var renderer, _] && Path.GetFileName(renderer) == SongClipUltra.Worker
            ? [launcher, Pin(UltraModule, "AIHub.SongClip.UltraMemory")]
            : [launcher];
        await RuntimeFileAudit.VerifyAsync("SongClip.Deno.Memory", tools, ApplicationBuildVersion.Value, files, token);
        return [Path.Combine(tools, Launcher), .. arguments];
    }

    private static PinnedTreeFile Pin(string name, string resource)
    {
        using var source = typeof(H3DenoMemory).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException("Missing H3 Deno memory adapter: " + name);
        return new PinnedTreeFile(name, source.Length, Convert.ToHexString(SHA256.HashData(source)));
    }
}
