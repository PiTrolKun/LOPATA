using System.IO;

namespace AIHub.Services.VideoEditor;

internal static class VideoAlphaOverlay
{
    // Keep RGBA in the portable master. The separately generated WebM exists only for playback.
    internal static async Task<VideoAsset> EncodeAsync(VideoProject project, string frames, string output,
        int fps, OutputProvenance facts, CancellationToken token)
    {
        await VideoRuntime.RunAsync(false, ["-v", "error", "-nostdin", "-n", "-framerate", VideoExport.N(fps),
            "-i", Path.Combine(frames, "frame-%03d.png"), "-an", "-threads", "2", "-c:v", "png", "-pix_fmt", "rgba",
            "-metadata", "LOPATA_VIDEO=" + facts.Json(), "-metadata", "encoded_by=LOPATA " + facts.ProgramVersion,
            "-movflags", "+faststart+use_metadata_tags", output], token);
        var asset = await VideoImport.ReadAsync(output, frames, token);
        if (!asset.HasAlpha) throw new IOException("VideoEditor.RuntimeAlphaMasterFailed");
        asset.Models = [.. facts.Models];
        await VideoPreviewAssets.PrepareAsync(project, asset, token);
        return asset;
    }
}
