using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace AIHub.Services.VideoEditor;

public sealed record VideoGlTransitionRequest(VideoGlTransitionDraft Draft, string TrackName, string? LeftId = null, string? RightId = null);

internal static class VideoGlTransitionWork
{
    internal static async Task ApplyAsync(VideoProject project, VideoGlTransitionRequest request, string work,
        Action<string, double> progress, CancellationToken token)
    {
        var cut = VideoGlTransitions.Resolve(project, request.Draft, request.LeftId, request.RightId);
        if (cut.Track.Locked) throw new InvalidOperationException("VideoEditor.GlSelectCut");
        var fps = Math.Min(project.Fps, 60);
        var frames = Math.Max(2, (int)Math.Round(request.Draft.Duration * fps));
        var left = frames / 2;
        var right = frames - left;
        var before = left / fps;
        var after = right / fps;
        if (before - cut.Left.Duration > .00001 || after - cut.Right.Duration > .00001)
            throw new InvalidDataException("VideoEditor.GlDurationTooLong");
        var old = project.Tracks.FirstOrDefault(track => track.Clips.Any(clip =>
            clip.GlTransition is { } effect && effect.LeftId == cut.Left.Id && effect.RightId == cut.Right.Id));
        if (old?.Locked == true || old is null && project.Tracks.Count >= 256)
            throw new InvalidOperationException("VideoEditor.GlSelectCut");
        if (project.Tracks.Where(track => track != old).SelectMany(track => track.Clips).Any(clip =>
            clip.GlTransition is { } effect && (effect.LeftId == cut.Right.Id || effect.RightId == cut.Left.Id) &&
            clip.Start < cut.At + after && clip.Start + clip.Duration > cut.At - before))
            throw new InvalidDataException("VideoEditor.GlDurationTooLong");

        var smooth = request.Draft.Preset == VideoMotionSmoothing.Preset;
        var preparing = smooth ? "VideoEditor.MotionPreparing" : "VideoEditor.GlPreparing";
        var rendering = smooth ? "VideoEditor.MotionRendering" : "VideoEditor.GlRendering";
        var revision = smooth ? VideoMotionSmoothing.Revision : VideoGlTransitions.Version;
        progress(preparing, 0);
        var stopwatch = Stopwatch.StartNew();
        var size = Math.Min(1, 3840d / Math.Max(project.Width, project.Height));
        var width = Math.Max(16, 2 * (int)Math.Round(project.Width * size / 2));
        var height = Math.Max(16, 2 * (int)Math.Round(project.Height * size / 2));
        var local = Path.Combine(work, "gl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(local);
        try
        {
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            if (!smooth) files["/transition.glsl"] = await VideoGlTransitions.ShaderAsync(request.Draft.Preset, token);
            await ExtractAsync(cut.Left, Math.Max(0, cut.Left.Duration - before), smooth ? 1 : left, "from");
            progress(preparing, .12);
            await ExtractAsync(cut.Right, smooth ? (right - 1) / fps : 0, smooth ? 1 : right, "to");
            progress(rendering, .25);
            void RenderProgress(double value) => progress(rendering, .25 + .65 * value);
            string? renderer;
            if (smooth)
            {
                await VideoMotionSmoothing.RenderAsync(files["/from/0.png"], files["/to/0.png"], local, frames, RenderProgress, token);
                renderer = "cpu-motion";
            }
            else
            {
                var result = await VideoWebGlRenderer.RunAsync(new("AIHub.VideoGlTransitionScript", files, new Dictionary<string, string>()),
                    local, new { width, height, frames, before = left }, width, height, frames, TimeSpan.FromMinutes(6),
                    "VideoEditor.RuntimeGlFailed", RenderProgress, token);
                renderer = result.GetProperty("renderer").GetString();
            }
            var master = local + ".mp4";
            var facts = new OutputProvenance { Scenario = smooth ? "video-editor/motion-smoothing" : "video-editor/gl-transition", CreatedUtc = project.CreatedUtc,
                ModelHistory = "recorded-project", Models = project.Asset(cut.Left.AssetId!).Models.Concat(project.Asset(cut.Right.AssetId!).Models).Distinct().ToArray(),
                GenerationSeconds = stopwatch.Elapsed.TotalSeconds };
            var transition = VideoGlTransitions.Attach(project, cut, request.Draft.Preset, before, after);
            await VideoRuntime.RunAsync(false, ["-v", "error", "-nostdin", "-n", "-framerate", VideoExport.N(fps), "-i",
                Path.Combine(local, "frame-%03d.png"), "-an", "-c:v", "libopenh264", "-b:v", "24M", "-pix_fmt", "yuv420p",
                "-metadata", "LOPATA_VIDEO=" + facts.Json(), "-metadata", "encoded_by=LOPATA " + facts.ProgramVersion,
                "-metadata", (smooth ? "VIDEO_TRANSITION=" : "GL_TRANSITION=") + request.Draft.Preset + "@" + revision,
                "-movflags", "+faststart+use_metadata_tags", master], token);
            var asset = await VideoImport.ReadAsync(master, local, token);
            asset.Name = request.TrackName + " · " + request.Draft.Preset + ".mp4";
            asset.GlTransitionPreset = request.Draft.Preset;
            await VideoPreviewAssets.PrepareAsync(project, asset, token);

            var previousAsset = old?.Clips.FirstOrDefault(clip => clip.GlTransition?.LeftId == cut.Left.Id)?.AssetId;
            var clip = new VideoClip { AssetId = asset.Id, Start = cut.At - before, Duration = before + after, GlTransition = transition };
            if (old is not null)
            {
                var previous = old.Clips.Single(item => item.GlTransition?.LeftId == cut.Left.Id && item.GlTransition.RightId == cut.Right.Id);
                clip.Id = previous.Id;
                old.Clips[old.Clips.IndexOf(previous)] = clip;
            }
            else project.Tracks.Insert(0, new() { Kind = "video", Name = request.TrackName, OverlayLayer = true, Clips = [clip] });
            project.Assets.Add(asset);
            if (previousAsset is not null && !project.Tracks.SelectMany(track => track.Clips).Any(item => item.AssetId == previousAsset))
                project.Assets.RemoveAll(item => item.Id == previousAsset);
            if (project.GlTransitionDraft == request.Draft) project.GlTransitionDraft = null;
            OwnedProcessRegistry.Log(smooth ? "motion_transition_rendered" : "gl_transition_rendered", "VideoEditor",
                detail: $"preset={request.Draft.Preset};version={revision};frames={frames};size={width}x{height};renderer={renderer};elapsedMs={stopwatch.ElapsedMilliseconds}");

            async Task ExtractAsync(VideoClip source, double from, int count, string side)
            {
                var inputAsset = project.Asset(source.AssetId!);
                var single = JsonSerializer.Deserialize<VideoClip>(JsonSerializer.Serialize(source))!;
                single.Start = 0;
                var slice = new VideoProject { Name = side, Width = width, Height = height, Fps = fps,
                    Assets = [inputAsset], Tracks = [new() { Name = side, Kind = "video", Clips = [single] }] };
                var sample = Path.Combine(local, side + ".mp4");
                await VideoExport.RunAsync(slice, sample, new(width, height, fps, from, Math.Min(single.Duration, from + count / fps),
                    false, false, 24), Guid.NewGuid().ToString("N"), null, token);
                await VideoRuntime.RunAsync(false, ["-v", "error", "-nostdin", "-n", "-i", sample, "-map", "0:v:0",
                    "-frames:v", count.ToString(), "-start_number", "0", "-threads", "2", Path.Combine(local, side + "-%03d.png")], token);
                var images = Directory.GetFiles(local, side + "-*.png").Order().ToArray();
                if (images.Length == 0) throw new IOException("VideoEditor.RuntimeGlFailed: " + side);
                for (var index = 0; index < count; index++)
                    files[$"/{side}/{index}.png"] = images[Math.Min(index, images.Length - 1)];
            }
        }
        finally
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(local)) File.Delete(file);
                Directory.Delete(local);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                OwnedProcessRegistry.Log("gl_work_cleanup_pending", "VideoEditor", detail: error.GetType().Name);
            }
        }
    }
}
