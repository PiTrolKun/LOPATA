using System.IO;
using System.Text;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.SongClip;

internal static partial class SongClipIntro
{
    private static async Task<bool> TryCopyVideoAsync(Composition clip, Source source, string work, string output,
        string[] metadata, IProgress<ExportProgress>? progress, CancellationToken token)
    {
        if (source.VideoCodec != "h264" || source.DecoderHash.Length == 0 || source.Frames <= 0 ||
            source.VideoDelay != 0 || Math.Abs(source.Frames / source.Fps - source.Duration) > .05)
            return false;

        bool nvenc = source.Encoder.EndsWith(" h264_nvenc", StringComparison.OrdinalIgnoreCase);
        if (!nvenc && !source.Encoder.EndsWith(" libopenh264", StringComparison.OrdinalIgnoreCase)) return false;

        var prefix = Path.Combine(work, "intro-video.mp4");
        var prefixGraph = Path.Combine(work, "intro-cards.txt");
        await File.WriteAllTextAsync(prefixGraph, string.Join(";\n", CardFilters(clip)), new UTF8Encoding(false), token);
        var args = CardInputs(clip, clip.Seconds);
        args.AddRange(["-/filter_complex", prefixGraph, "-map", "[cards]", "-an", "-frames:v", clip.Frames.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-pix_fmt", "yuv420p", "-r", clip.Rate]);
        if (nvenc)
            args.AddRange(["-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", "16", "-b:v", "0",
                "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709"]);
        else
            args.AddRange(["-c:v", "libopenh264", "-b:v", Bitrate(clip, source)]);
        args.AddRange(["-f", "mp4", prefix]);
        try { await VideoRuntime.RunAsync(false, args, token); }
        catch (VideoGenerationWorkerCrashException error) when (nvenc && NvencUnavailable(error.Message))
        {
            OwnedProcessRegistry.Log("song_clip_intro_nvenc_unavailable", "SongClip", detail: error.Message);
            return false;
        }

        // A single MP4 decoder configuration must describe both segments.
        // Concat is allowed only after comparing the actual encoded headers and frame grid.
        var encoded = await DescribeAsync(prefix, token);
        if (encoded.DecoderHash != source.DecoderHash || encoded.TimeBase != source.TimeBase ||
            encoded.Rate != source.Rate || encoded.Frames != clip.Frames ||
            encoded.Width != source.Width || encoded.Height != source.Height)
            return false;

        await UpscaleFfmpeg.PrepareAsync(token);
        var audio = Path.Combine(work, "intro-audio.mp4");
        progress?.Report(new("SongClip.Intro.PreparingAudio"));
        await BuildSoundtrackAsync(clip, source, work, audio, token);

        var concat = Path.Combine(work, "intro.ffconcat");
        await File.WriteAllLinesAsync(concat,
            ["ffconcat version 1.0", "file " + ConcatPath(prefix), "duration " + N(clip.Seconds), "file " + ConcatPath(source.File)],
            new UTF8Encoding(false), token);
        progress?.Report(new("SongClip.Intro.Copying", 0));
        var joinArgs = new List<string>
        {
            "-nostdin", "-v", "warning", "-n", "-progress", "pipe:1", "-nostats",
            "-f", "concat", "-safe", "0", "-auto_convert", "0", "-i", concat, "-i", audio, "-i", source.File,
            "-map", "0:v:0", "-map", "1:a:0", "-map_metadata", "2", "-c", "copy", "-movflags", "+faststart+use_metadata_tags"
        };
        joinArgs.AddRange(metadata);
        joinArgs.AddRange(["-f", "mp4", output]);
        var (exit, _, diagnostic) = await UpscaleFfmpeg.ExecuteAsync(false, joinArgs, token, "SongClip.Intro.Copy",
            ProgressLines(progress, "SongClip.Intro.Copying", clip.Seconds + source.Duration));
        if (exit != 0) throw VideoGenerationWorkerCrashException.FromExit(exit, "VideoEditor.RuntimeFailed: " + diagnostic);
        if (diagnostic.Contains("non-monoton", StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(output);
            return false;
        }
        return true;
    }

    private static async Task BuildSoundtrackAsync(Composition clip, Source source, string work, string output, CancellationToken token)
    {
        var filters = new List<string>();
        AddSoundFilters(filters, clip, source, 0, 1);
        var graph = Path.Combine(work, "intro-sound.txt");
        await File.WriteAllTextAsync(graph, string.Join(";\n", filters), new UTF8Encoding(false), token);
        var args = new List<string> { "-nostdin", "-v", "error", "-n", "-i", clip.Sound };
        if (source.Channels > 0) args.AddRange(["-i", source.File]);
        args.AddRange(["-/filter_complex", graph, "-map", "[audio]", "-c:a", "aac", "-b:a", "192k",
            "-t", N(clip.Seconds + source.Duration), "-f", "mp4", output]);
        await VideoRuntime.RunAsync(false, args, token);
    }

    private static string ConcatPath(string path) =>
        "'" + path.Replace('\\', '/').Replace("'", "'\\''", StringComparison.Ordinal) + "'";

    private static bool NvencUnavailable(string diagnostic) =>
        diagnostic.Contains("Cannot load", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("NVENC capable devices", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("unsupported device", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("no capable devices", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("does not support", StringComparison.OrdinalIgnoreCase) ||
        diagnostic.Contains("OpenEncodeSessionEx failed", StringComparison.OrdinalIgnoreCase);
}
