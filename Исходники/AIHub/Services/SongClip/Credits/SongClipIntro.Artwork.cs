using System.IO;
using System.Text;
using AIHub.Services.SongClip.Credits;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.SongClip;

internal static partial class SongClipIntro
{
    // A preview part borrows the selected clip's format, never its frames or audio.
    internal static async Task<Preview> PreviewPartAsync(Artwork artwork, string song, string title,
        int width, int height, CancellationToken token, string? reference = null, IProgress<ExportProgress>? progress = null)
    {
        if (artwork.Intro == (artwork.Credits.Frames > 0))
            throw new ArgumentException("Expected one preview part.", nameof(artwork));
        using var audit = ComponentAudit.CaptureOperation();
        await VideoRuntime.PrepareAsync(token);
        var directory = Directory.CreateTempSubdirectory("lopata-art-");
        var preview = new Preview(directory);
        try
        {
            var source = reference == null ? null : await DescribeAsync(reference, token);
            width = source?.Width ?? width;
            height = source?.Height ?? height;
            double scale = Math.Min(1, 960d / Math.Max(width, height));
            await RenderArtworkAsync(artwork, null, song, title, directory.FullName, preview.File,
                Math.Max(2, (int)Math.Round(width * scale / 2) * 2), Math.Max(2, (int)Math.Round(height * scale / 2) * 2),
                [], progress, token, source);
            return preview;
        }
        catch { preview.Dispose(); throw; }
    }

    private static async Task RenderArtworkAsync(Artwork art, Source? source, string song, string title, string work,
        string output, int width, int height, string[] metadata, IProgress<ExportProgress>? progress, CancellationToken token,
        Source? previewFormat = null)
    {
        var format = previewFormat ?? source;
        var shape = new Composition("", "", "", width, height, format?.Rate ?? "24/1", format?.Fps ?? 24);
        var video = new List<Segment>();
        var tracks = new List<Track>();
        double duration = 0;
        if (art.Intro)
        {
            var cards = await PrepareCompositionAsync(song, title, work, CreditRenderer.W, CreditRenderer.H,
                shape.Rate, shape.Fps, token);
            int neon = art.Age18 ? FrameCount(96, shape.Fps) : 0;
            if (neon > 0)
            {
                var sound = Path.Combine(work, "neon.wav");
                await Task.Run(() => CreditSound.WriteNeon(sound), token);
                tracks.Add(new(sound, 0));
            }
            tracks.Add(new(cards.Sound, neon / shape.Fps));
            string intro = Path.Combine(work, "opening.mp4");
            int frames = neon + cards.Frames;
            await EncodeArtAsync(shape, format, intro, frames, send => DrawOpening(cards, art.Age18, send), progress, token);
            duration = frames / shape.Fps;
            video.Add(new(intro, 0, duration, frames));
        }
        if (source != null)
        {
            video.Add(new(source.File, duration + source.VideoDelay, source.Duration, source.Frames));
            if (source.Channels > 0) tracks.Add(new(source.File, duration + source.AudioDelay));
            // Include the complete audio tail, rounding up to the next output frame.
            duration += Math.Ceiling(source.Duration * shape.Fps - .0001) / shape.Fps;
        }
        if (art.Credits.Frames > 0)
        {
            var sound = Path.Combine(work, "rain.wav");
            var suffix = Path.Combine(work, "end.mp4");
            int frames = FrameCount(art.Credits.Frames, shape.Fps);
            await Task.Run(() => CreditSound.WriteCredits(sound, art.Credits, token), token);
            await EncodeArtAsync(shape, format, suffix, frames,
                send => CreditRenderer.Draw(art.Credits, AdaptFps(send, shape.Fps), token), progress, token);
            video.Add(new(suffix, duration, frames / shape.Fps, frames));
            tracks.Add(new(sound, duration));
            duration += frames / shape.Fps;
        }
        if (tracks.Count == 0 || video.Count == 0) throw new InvalidDataException("SongClip.Credits.Empty");
        progress?.Report(new("SongClip.Intro.PreparingAudio"));
        var audio = Path.Combine(work, "audio.mp4");
        await AudioAsync(tracks, audio, duration, OutputChannels(source), token);
        bool copy = await CanJoinAsync(video, source, duration, token);
        if (!copy || !await JoinAsync(video, source, shape, work, audio, output, duration, metadata, progress, token))
        {
            copy = false;
            await OverlayAsync(video, source, shape, audio, output, duration, metadata, progress, token);
        }
        progress?.Report(new("SongClip.Intro.Finalizing"));
        var actual = await DescribeAsync(output, token);
        if (actual.Width != width || actual.Height != height || Math.Abs(actual.Fps - shape.Fps) > .001 ||
            actual.Channels != OutputChannels(source) || Math.Abs(actual.Duration - duration) > Math.Max(.06, 1.5 / shape.Fps) ||
            Math.Abs(actual.Frames - Math.Round(duration * shape.Fps)) > (copy ? 0 : 1) ||
            source != null && metadata.Length > 0 && (actual.Tags.GetValueOrDefault("LOPATA_VIDEO") != source.Tags.GetValueOrDefault("LOPATA_VIDEO") ||
                actual.Tags.GetValueOrDefault("LOPATA_INTRO") != metadata.Last().Substring("LOPATA_INTRO=".Length) ||
                copy && actual.DecoderHash != source.DecoderHash))
            throw new InvalidDataException("SongClip.Intro.ExportInvalid");
    }

    private static async Task AudioAsync(List<Track> tracks, string audio, double duration, int channels, CancellationToken token)
    {
        var args = new List<string> { "-nostdin", "-v", "error", "-n" };
        var filters = new List<string>();
        var inputs = new StringBuilder();
        for (int i = 0; i < tracks.Count; i++)
        {
            var track = tracks[i];
            args.AddRange(["-i", track.File]);
            long delay = (long)Math.Round(track.Start * AudioRate);
            filters.Add($"[{i}:a:0]asetpts=PTS-STARTPTS,aresample={AudioRate}:out_chlayout={channels}c,adelay={delay}S:all=1[a{i}]");
            inputs.Append($"[a{i}]");
        }
        filters.Add($"{inputs}amix=inputs={tracks.Count}:duration=longest:normalize=0,apad[out]");
        args.AddRange(["-filter_complex", string.Join(';', filters), "-map", "[out]", "-map_metadata", "-1",
            "-c:a", "aac", "-b:a", "192k", "-t", N(duration), "-f", "mp4", audio]);
        await VideoRuntime.RunAsync(false, args, token);
    }

    private static async Task<bool> CanJoinAsync(List<Segment> video, Source? source, double duration, CancellationToken token)
    {
        if (video.Count == 1) return true;
        if (source == null || source.VideoDelay != 0 || source.DecoderHash.Length == 0 || source.Frames <= 0 ||
            source.VideoCodec != "h264" || video.Sum(s => s.Frames) != Math.Round(duration * source.Fps)) return false;
        foreach (var item in video.Where(segment => segment.File != source.File))
        {
            var encoded = await DescribeAsync(item.File, token);
            if (encoded.DecoderHash != source.DecoderHash || encoded.TimeBase != source.TimeBase ||
                encoded.Rate != source.Rate || encoded.Frames != item.Frames ||
                encoded.Width != source.Width || encoded.Height != source.Height) return false;
        }
        return true;
    }

    private static async Task<bool> JoinAsync(List<Segment> video, Source? source, Composition shape,
        string work, string audio, string output, double duration, string[] metadata,
        IProgress<ExportProgress>? progress, CancellationToken token)
    {
        var args = new List<string> { "-nostdin", "-v", "warning", "-n", "-progress", "pipe:1", "-nostats" };
        if (video.Count > 1)
        {
            await UpscaleFfmpeg.PrepareAsync(token);
            string concat = Path.Combine(work, "art.ffconcat");
            var lines = new List<string> { "ffconcat version 1.0" };
            foreach (var segment in video)
            {
                lines.Add("file " + ConcatPath(segment.File));
                lines.Add("duration " + N(segment.Frames / shape.Fps));
            }
            await File.WriteAllLinesAsync(concat, lines, new UTF8Encoding(false), token);
            args.AddRange(["-f", "concat", "-safe", "0", "-auto_convert", "0", "-i", concat]);
        }
        else args.AddRange(["-i", video[0].File]);
        args.AddRange(["-i", audio]);
        if (source != null) args.AddRange(["-i", source.File]);
        args.AddRange(["-map", "0:v:0", "-map", "1:a:0", "-map_metadata", source == null ? "-1" : "2",
            "-c", "copy", "-movflags", "+faststart+use_metadata_tags"]);
        args.AddRange(metadata);
        args.AddRange(["-f", "mp4", output]);
        var update = ProgressLines(progress, "SongClip.Intro.Copying", duration);
        if (video.Count == 1)
        {
            await VideoRuntime.RunAsync(false, args, token, update);
            return true;
        }
        var (exit, _, diagnostic) = await UpscaleFfmpeg.ExecuteAsync(false, args, token, "SongClip.Intro.Copy", update);
        if (exit != 0) throw VideoGenerationWorkerCrashException.FromExit(exit, "VideoEditor.RuntimeFailed: " + diagnostic);
        if (!diagnostic.Contains("non-monoton", StringComparison.OrdinalIgnoreCase)) return true;
        File.Delete(output);
        return false;
    }

    private static async Task OverlayAsync(List<Segment> video, Source? source, Composition shape, string audio,
        string output, double duration, string[] metadata, IProgress<ExportProgress>? progress, CancellationToken token)
    {
        var args = new List<string> { "-nostdin", "-v", "error", "-n", "-filter_complex_threads", "1",
            "-f", "lavfi", "-i", $"color=c=black:s={shape.Width}x{shape.Height}:r={shape.Rate}:d={N(duration)}" };
        var filters = new List<string> { "[0:v]format=yuv420p,setsar=1[v0]" };
        string tags = "-1";
        int i = 0;
        foreach (var item in video)
        {
            i++;
            if (item.File == source?.File) tags = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            args.AddRange(["-i", item.File]);
            string resize = item.File == source?.File && (source.Width != shape.Width || source.Height != shape.Height)
                ? $"scale={shape.Width}:{shape.Height}," : "";
            filters.Add($"[{i}:v:0]setpts=PTS-STARTPTS+round({N(item.Start)}/TB),{resize}format=yuv420p,setsar=1[p{i}]");
            filters.Add($"[v{i - 1}][p{i}]{Overlay}[v{i}]");
        }
        args.AddRange(["-i", audio, "-filter_complex", string.Join(';', filters), "-map", $"[v{i}]", "-map", $"{i+1}:a:0",
            "-map_metadata", tags, "-c:v", "libopenh264", "-b:v", Bitrate(shape, metadata.Length == 0 ? null : source), "-pix_fmt", "yuv420p",
            "-r", shape.Rate, "-c:a", "copy", "-t", N(duration), "-movflags", "+faststart+use_metadata_tags"]);
        args.AddRange(metadata);
        args.AddRange(["-progress", "pipe:1", "-nostats", "-f", "mp4", output]);
        await VideoRuntime.RunAsync(false, args, token, ProgressLines(progress, "SongClip.Intro.Encoding", duration));
    }
}
