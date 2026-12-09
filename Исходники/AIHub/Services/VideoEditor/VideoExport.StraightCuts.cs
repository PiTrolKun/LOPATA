using System.Text.Json;

namespace AIHub.Services.VideoEditor;

internal static partial class VideoExport
{
    private sealed class StraightCutExportException(Exception inner) : Exception(inner.Message, inner);

    private static async Task<bool> CanExportStraightCutsAsync(
        VideoProject project, VideoExportOptions options, CancellationToken token)
    {
        if (options.Width != project.Width || options.Height != project.Height ||
            Math.Abs(options.Fps - project.Fps) > 1e-8)
            return false;

        var clips = project.CompositingTracks()
            .Where(track => track.Kind == "video" && !track.Hidden && !track.Muted)
            .SelectMany(track => track.Clips)
            .OrderBy(clip => clip.Start);
        var checkedAssets = new HashSet<string>();
        double previousEnd = 0;
        foreach (var clip in clips)
        {
            if (clip.Start + 1e-8 < previousEnd ||
                clip.AssetId is not { } id || clip.Text is not null || clip.GlTransition is not null ||
                clip.Freeze || clip.Speed != 1 || clip.Opacity != 1 || clip.FadeIn != 0 || clip.FadeOut != 0 ||
                clip.X != 0 || clip.Y != 0 || clip.Scale != 1 || clip.Rotation != 0 ||
                clip.Brightness != 0 || clip.Contrast != 1 || clip.Saturation != 1 ||
                clip.CropLeft != 0 || clip.CropTop != 0 || clip.CropRight != 0 || clip.CropBottom != 0)
                return false;
            previousEnd = clip.Start + clip.Duration;
            var asset = project.Asset(id);
            if (asset.Kind != "video" || asset.HasAlpha || asset.Width != options.Width || asset.Height != options.Height ||
                (checkedAssets.Add(id) && !await MatchesExportAsync(asset, token)))
                return false;
        }
        return checkedAssets.Count > 0;
    }

    private static async Task<bool> MatchesExportAsync(VideoAsset asset, CancellationToken token)
    {
        try
        {
            using var metadata = await VideoRuntime.ProbeAsync(asset.Path, token);
            foreach (var stream in metadata.RootElement.GetProperty("streams").EnumerateArray())
            {
                if (stream.GetProperty("index").GetInt32() != asset.VideoStream) continue;
                return stream.GetProperty("codec_type").GetString() == "video" &&
                    stream.GetProperty("pix_fmt").GetString() == "yuv420p" &&
                    (!stream.TryGetProperty("sample_aspect_ratio", out var sar) || sar.GetString() is "1:1" or "N/A") &&
                    (!stream.TryGetProperty("color_range", out var range) || range.GetString() is "tv" or "unknown") &&
                    !stream.TryGetProperty("side_data_list", out _) &&
                    (!stream.TryGetProperty("tags", out var tags) || !tags.TryGetProperty("rotate", out _));
            }
        }
        catch (Exception error) when (error is System.IO.IOException or JsonException or KeyNotFoundException)
        {
            // Missing or unrecognized timing metadata leaves the standard composition route available.
        }
        return false;
    }

}
