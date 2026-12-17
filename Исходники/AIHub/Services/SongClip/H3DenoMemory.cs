using System.IO;
using System.Security.Cryptography;

namespace AIHub.Services.SongClip;

// A process-local memory policy, independent of the sampling adapters in saved shot identities.
internal static class H3DenoMemory
{
    internal const string Launcher = "song_clip_deno_memory.py";

    internal static bool IsRenderer(string? worker) => worker is SongClipDeno.Worker or SongClipDeno.AcceleratedWorker
        or SongClipDeno.TurboWorker or SongClipDeno.SceneTurboWorker or SongClipDenoCodecOpsd.Worker or SongClipUltra.Worker;

    internal static async Task<string[]> LaunchAsync(string tools, string[] arguments, CancellationToken token)
    {
        using var source = typeof(H3DenoMemory).Assembly.GetManifestResourceStream("AIHub.SongClip.DenoMemory")
            ?? throw new InvalidDataException("Missing H3 Deno memory adapter.");
        var file = new PinnedTreeFile(Launcher, source.Length, Convert.ToHexString(SHA256.HashData(source)));
        await RuntimeFileAudit.VerifyAsync("SongClip.Deno.Memory", tools, ApplicationBuildVersion.Value, [file], token);
        return [Path.Combine(tools, Launcher), .. arguments];
    }
}
