using System.IO;
using System.Security.Cryptography;
using AIHub.Models;

namespace AIHub.Services.SongClip;

// A process-local memory policy, independent of the sampling adapters in saved shot identities.
internal static class H3DenoMemory
{
    internal const string Launcher = "song_clip_deno_memory.py";
    internal const string Sparse = "song_clip_deno_sparse.py";
    internal const string Projection = "song_clip_deno_projection.py";
    internal const string UltraModule = "song_clip_deno_ultra_memory.py";

    internal static bool IsRenderer(string? worker) => worker is SongClipDeno.Worker or SongClipDeno.AcceleratedWorker
        or SongClipDeno.TurboWorker or SongClipDeno.SceneTurboWorker or SongClipDenoCodecOpsd.Worker or SongClipUltra.Worker or SongClipUltraImprovements.Worker;

    // Retain the original five-second, standard-grid launcher contract.
    // The worker chooses its policy from the actual shape and device for each pass.
    internal static bool NeedsGridPolicy(string? worker, DenoQuality quality, IEnumerable<SongClipMontageShot> shots) =>
        IsRenderer(worker) && !SongClipUltraImprovements.IsUltra(worker)
        && (quality.HasFlag(DenoQuality.Background) || shots.Any(shot => shot.DurationSeconds > 5));

    internal static async Task<string[]> LaunchAsync(string tools, string[] arguments, CancellationToken token,
        bool largeGrid = false)
    {
        var launcher = Pin(Launcher, "AIHub.SongClip.DenoMemory");
        var renderer = arguments is [var first, var second, ..]
            ? Path.GetFileName(first) is "song_clip_deno_preview.py" or "song_clip_live_preview.py"
                ? second : Path.GetFileName(first)
            : null;
        if (largeGrid && (!IsRenderer(renderer) || SongClipUltraImprovements.IsUltra(renderer)))
            throw new InvalidDataException("Unexpected renderer for large Deno grid.");
        PinnedTreeFile[] files = largeGrid || SongClipUltraImprovements.IsUltra(renderer) || renderer == "h3_worker.py"
            ? [launcher, Pin(UltraModule, "AIHub.SongClip.UltraMemory"),
               Pin(Projection, "AIHub.SongClip.DenoProjection"), Pin(Sparse, "AIHub.SongClip.DenoSparse")]
            : [launcher];
        await RuntimeFileAudit.VerifyAsync("SongClip.Deno.Memory", tools, ApplicationBuildVersion.Value, files, token);
        var script = Path.Combine(tools, Launcher);
        return largeGrid ? [script, "--large-grid", .. arguments] : [script, .. arguments];
    }

    private static PinnedTreeFile Pin(string name, string resource)
    {
        using var source = typeof(H3DenoMemory).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException("Missing H3 Deno memory adapter: " + name);
        return new PinnedTreeFile(name, source.Length, Convert.ToHexString(SHA256.HashData(source)));
    }
}
