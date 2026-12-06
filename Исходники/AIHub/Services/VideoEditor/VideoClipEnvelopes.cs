namespace AIHub.Services.VideoEditor;

internal enum VideoEnvelopeHandle { FadeIn, FadeOut, Level }

internal readonly record struct VideoClipEnvelope(string Id, double FadeIn, double FadeOut, double Opacity, double Volume)
{
    internal static VideoClipEnvelope Read(VideoClip clip) => new(clip.Id, clip.FadeIn, clip.FadeOut, clip.Opacity, clip.Volume);
}

internal sealed record VideoEnvelopeEdit(VideoEnvelopeHandle Handle, bool Audio, double Initial, double Maximum,
    VideoClipEnvelope[] Original)
{
    internal VideoClipEnvelope[] At(double value) => Original.Select(clip => Handle switch
    {
        VideoEnvelopeHandle.FadeIn => clip with { FadeIn = value },
        VideoEnvelopeHandle.FadeOut => clip with { FadeOut = value },
        _ => Audio ? clip with { Volume = value } : clip with { Opacity = value },
    }).ToArray();
}

internal static class VideoClipEnvelopes
{
    internal static VideoEnvelopeEdit? Begin(VideoProject project, string id, VideoEnvelopeHandle handle)
    {
        var owner = project.Tracks.Single(track => track.Clips.Any(clip => clip.Id == id));
        if (owner.Locked) return null;
        var clip = owner.Clips.Single(clip => clip.Id == id);
        var audio = owner.Kind == "audio";
        var targets = new List<VideoClip> { clip };
        if (handle != VideoEnvelopeHandle.Level && !audio && clip.LinkId is { } link)
        {
            foreach (var track in project.Tracks.Where(track => track.Kind == "audio"))
            {
                var matching = track.Clips.Where(companion => companion.LinkId == link).ToArray();
                if (track.Locked && matching.Length != 0) return null;
                targets.AddRange(matching);
            }
        }

        var initial = handle switch
        {
            VideoEnvelopeHandle.FadeIn => clip.FadeIn,
            VideoEnvelopeHandle.FadeOut => clip.FadeOut,
            _ => audio ? clip.Volume : clip.Opacity,
        };
        var maximum = handle == VideoEnvelopeHandle.Level
            ? audio ? Math.Max(2, clip.Volume) : 1
            : targets.Min(target => target.Duration);
        return new(handle, audio, initial, maximum, targets.Select(VideoClipEnvelope.Read).ToArray());
    }

    internal static void Apply(VideoProject project, IReadOnlyList<VideoClipEnvelope> values)
    {
        var byId = values.ToDictionary(value => value.Id);
        var tracks = project.Tracks.Where(track => track.Clips.Any(clip => byId.ContainsKey(clip.Id))).ToArray();
        if (tracks.Any(track => track.Locked)) throw new InvalidOperationException("VideoEditor.SelectionLocked");
        var clips = tracks.SelectMany(track => track.Clips).Where(clip => byId.ContainsKey(clip.Id)).ToArray();
        if (clips.Length != values.Count) throw new InvalidOperationException("VideoEditor.InvalidProject");
        foreach (var clip in clips)
        {
            var value = byId[clip.Id];
            clip.FadeIn = value.FadeIn;
            clip.FadeOut = value.FadeOut;
            clip.Opacity = value.Opacity;
            clip.Volume = value.Volume;
        }
    }
}
