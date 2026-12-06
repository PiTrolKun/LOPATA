namespace AIHub.Services.VideoEditor;

internal static class VideoOverlays
{
    internal static bool IsMaterial(VideoAsset asset) => asset.HasAlpha || asset.Kind is "image" or "svg";

    internal static VideoClip Insert(VideoProject project, VideoAsset asset, string trackName, double position)
    {
        if (!IsMaterial(asset)) throw new InvalidOperationException("VideoEditor.UnsupportedMedia");
        if (project.Tracks.Count >= 256) throw new InvalidOperationException("VideoEditor.MoveTrackLimit");
        var duration = asset.Kind == "video" ? asset.Duration : Math.Min(2, Math.Max(1 / project.Fps, project.Duration - position));
        var clip = new VideoClip { AssetId = asset.Id, Start = position, Duration = duration };
        if (project.Assets.All(existing => existing.Id != asset.Id)) project.Assets.Add(asset);
        var track = new VideoTrack { Kind = "video", Name = trackName, OverlayLayer = true, Clips = [clip] };
        project.Tracks.Insert(0, track);
        return clip;
    }
}
