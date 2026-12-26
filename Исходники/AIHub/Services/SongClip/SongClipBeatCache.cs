using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;

namespace AIHub.Services.SongClip;

// This module only controls the location of Numba temporary files. Audit it independently
// of the render adapters so changing cache I/O does not invalidate completed scenes.
internal static class SongClipBeatCache
{
    internal static async Task ConfigureAsync(ProcessStartInfo info, string job, CancellationToken token)
    {
        using var module = typeof(SongClipBeatCache).Assembly.GetManifestResourceStream("AIHub.SongClip.NumbaCache")
            ?? throw new InvalidDataException("Missing SongClip Numba cache locator.");
        await RuntimeFileAudit.VerifyAsync("SongClip.BeatCache", Path.Combine(AppContext.BaseDirectory, "Tools"),
            ApplicationBuildVersion.Value,
            [new("song_clip_numba.py", module.Length, Convert.ToHexString(SHA256.HashData(module)))], token);
        var root = Path.GetFullPath(job);
        info.Environment["LOPATA_SONG_CLIP_JOB"] = root;
        info.Environment["NUMBA_CACHE_DIR"] = Path.Combine(root, "numba-cache");
        info.Environment["NUMBA_CACHE_LOCATOR_CLASSES"] = "song_clip_numba.SongClipCacheLocator";
    }
}
