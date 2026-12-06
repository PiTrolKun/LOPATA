namespace AIHub.Services.VideoEditor;

internal static class VideoFramePosition
{
    private const double FrameEpsilon = 1e-8;

    internal static long Last(VideoProject project) =>
        Math.Max(0, (long)Math.Ceiling(project.Duration * project.Fps - FrameEpsilon) - 1);

    internal static long At(VideoProject project, double time) =>
        Math.Clamp((long)Math.Floor(time * project.Fps + FrameEpsilon), 0, Last(project));

    internal static double? CutNear(VideoProject project, double time)
    {
        const double edgeTolerance = 1e-9;
        var frameDuration = 1 / project.Fps;
        return project.Tracks.Where(track => track.Kind == "video" && !track.Hidden && !track.Muted)
            .SelectMany(track => track.Clips.Where(next =>
                Math.Abs(next.Start - time) <= frameDuration + edgeTolerance &&
                track.Clips.Any(previous => previous != next &&
                    Math.Abs(previous.Start + previous.Duration - next.Start) <= edgeTolerance)))
            .Select(clip => (double?)clip.Start)
            .MinBy(edge => Math.Abs(edge!.Value - time));
    }
}
