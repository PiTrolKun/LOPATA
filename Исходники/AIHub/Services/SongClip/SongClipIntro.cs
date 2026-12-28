using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Services.LyricVideo;
using AIHub.Services.VideoEditor;
using SkiaSharp;

namespace AIHub.Services.SongClip;

internal static partial class SongClipIntro
{
    private const double SongTitleSeconds = 2;
    private const int AudioRate = SongClipV21Signal.SampleRate;

    internal sealed class Preview(DirectoryInfo directory) : IDisposable
    {
        internal string File => Path.Combine(directory.FullName, "intro.mp4");
        public void Dispose() => _ = RemoveDirectoryAsync(directory);
    }

    internal sealed record ExportProgress(string Stage, double? Fraction = null);

    private sealed record Source(string File, int Width, int Height, string Rate, double Fps, double Duration,
        double VideoDelay, int Channels, double AudioDelay, double Bitrate, Dictionary<string, string> Tags,
        string VideoCodec, string DecoderHash, string Encoder, string TimeBase, long Frames);

    private sealed record Composition(string Brand, string Card, string Sound, int Width, int Height, string Rate, double Fps)
    {
        private int BrandFrames => (int)Math.Ceiling(SongClipV21Signal.DurationSeconds * Fps);
        private int TitleFrames => (int)Math.Ceiling(SongTitleSeconds * Fps);
        internal int Frames => BrandFrames + TitleFrames;
        internal double BrandSeconds => BrandFrames / Fps;
        internal double TitleSeconds => TitleFrames / Fps;
        internal double Seconds => Frames / Fps;
    }

    internal static async Task<Preview> PreviewAsync(string song, string fallbackTitle, int width, int height, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        await VideoRuntime.PrepareAsync(token);
        var directory = Directory.CreateTempSubdirectory("lopata-intro-");
        var preview = new Preview(directory);
        try
        {
            double scale = Math.Min(1, 960d / Math.Max(width, height));
            int previewWidth = Math.Max(2, (int)Math.Round(width * scale / 2) * 2);
            int previewHeight = Math.Max(2, (int)Math.Round(height * scale / 2) * 2);
            var composition = await PrepareCompositionAsync(song, fallbackTitle, directory.FullName,
                previewWidth, previewHeight, "24/1", 24, token);
            await RenderAsync(composition, directory.FullName, preview.File, null, [], null, token);
            await VerifyAsync(composition, preview.File, null, null, false, token);
            return preview;
        }
        catch
        {
            preview.Dispose();
            throw;
        }
    }

    internal static async Task ExportAsync(string input, string song, string fallbackTitle, string destination,
        CancellationToken token, IProgress<ExportProgress>? progress = null, Artwork? artwork = null)
    {
        var target = Path.GetFullPath(destination);
        if (target.Equals(Path.GetFullPath(input), StringComparison.OrdinalIgnoreCase) ||
            target.Equals(Path.GetFullPath(song), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SongClip.Intro.SameFile");

        using var audit = ComponentAudit.CaptureOperation();
        await VideoRuntime.PrepareAsync(token);
        var source = await DescribeAsync(input, token);
        var work = Directory.CreateTempSubdirectory("lopata-intro-");
        var staging = Path.Combine(Path.GetDirectoryName(target)!, $".lopata-intro-{Guid.NewGuid():N}.mp4");
        try
        {
            var provenance = new OutputProvenance
            {
                Scenario = "song-clip/intro-export",
                ModelHistory = source.Tags.ContainsKey("LOPATA_VIDEO") ? "preserved-in-LOPATA_VIDEO" : "source-generation-history-unknown"
            };
            progress?.Report(new("SongClip.Intro.Preparing"));
            var stamp = provenance.Json();
            string[] metadata = ["-metadata", "encoded_by=LOPATA " + provenance.ProgramVersion, "-metadata", "LOPATA_INTRO=" + stamp];
            if (artwork != null && (artwork.Credits.Frames > 0 || artwork is { Intro: true, Age18: true }))
            {
                await RenderArtworkAsync(artwork, source, song, fallbackTitle, work.FullName, staging,
                    source.Width, source.Height, metadata, progress, token);
            }
            else if (artwork is { Intro: false })
            {
                await using var original = File.OpenRead(input);
                await using var copy = File.Create(staging);
                await original.CopyToAsync(copy, token);
            }
            else
            {
                var composition = await PrepareCompositionAsync(song, fallbackTitle, work.FullName,
                    source.Width, source.Height, source.Rate, source.Fps, token);
                bool copied = await TryCopyVideoAsync(composition, source, work.FullName, staging, metadata, progress, token);
                if (!copied)
                {
                    progress?.Report(new("SongClip.Intro.Encoding", 0));
                    await RenderAsync(composition, work.FullName, staging, source, metadata, progress, token);
                }
                progress?.Report(new("SongClip.Intro.Finalizing"));
                await VerifyAsync(composition, staging, source, stamp, copied, token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(staging, target, true);
            CollectionExportJournal.Record(target, provenance.Scenario);
        }
        finally
        {
            try { File.Delete(staging); }
            finally { await RemoveDirectoryAsync(work); }
        }
    }

    private static async Task<Composition> PrepareCompositionAsync(string song, string fallbackTitle, string work,
        int width, int height, string rate, double fps, CancellationToken token)
    {
        using var songProbe = await VideoRuntime.ProbeAsync(song, token);
        var tags = AudioConversionMetadata.ProbeTags(songProbe.RootElement);
        var title = tags.GetValueOrDefault("title")?.Trim();
        var artist = tags.GetValueOrDefault("artist")?.Trim() ?? "";
        if (string.IsNullOrEmpty(title)) title = fallbackTitle;

        var brand = Path.Combine(work, "brand.png");
        var card = Path.Combine(work, "title.png");
        var sound = Path.Combine(work, "modem.wav");
        await Task.Run(() =>
        {
            using var drawing = new SceneDrawing();
            WriteCard(brand, width, height, canvas => ClipTitleCards.Brand(drawing, canvas, 255));
            WriteCard(card, width, height, canvas => ClipTitleCards.Song(drawing, canvas, title, artist));
            SongClipV21Signal.WriteWav(sound);
        }, token);
        return new(brand, card, sound, width, height, rate, fps);
    }

    private const string Overlay = "overlay=format=yuv420:eof_action=pass:repeatlast=0";

    private static List<string> CardInputs(Composition clip, double duration) =>
    [
        "-nostdin", "-v", "error", "-n", "-filter_complex_threads", "1",
        "-f", "lavfi", "-i", $"color=c=0x030a08:s={clip.Width}x{clip.Height}:r={clip.Rate}:d={N(duration)}",
        "-loop", "1", "-framerate", clip.Rate, "-t", N(clip.BrandSeconds), "-i", clip.Brand,
        "-loop", "1", "-framerate", clip.Rate, "-t", N(clip.TitleSeconds), "-i", clip.Card
    ];

    private static List<string> CardFilters(Composition clip) =>
    [
        "[0:v]format=yuv420p,setsar=1[base]",
        "[1:v]setsar=1[brand]",
        $"[base][brand]{Overlay}[opening]",
        $"[2:v]setpts=PTS+{N(clip.BrandSeconds)}/TB,setsar=1[title]",
        $"[opening][title]{Overlay}[cards]"
    ];

    private static void AddSoundFilters(List<string> filters, Composition clip, Source? source, int modemInput, int songInput)
    {
        string resample = $"aresample={AudioRate}:out_chlayout={OutputChannels(source)}c";
        if (source is not { Channels: > 0 })
        {
            filters.Add($"[{modemInput}:a]{resample},apad[audio]");
            return;
        }
        long delay = (long)Math.Round((clip.Seconds + source.AudioDelay) * AudioRate);
        filters.Add($"[{modemInput}:a]{resample},apad[modem]");
        filters.Add($"[{songInput}:a:0]asetpts=PTS-STARTPTS,{resample},adelay={delay}S:all=1[song]");
        filters.Add("[modem][song]amix=inputs=2:duration=first:normalize=0[audio]");
    }

    private static async Task RenderAsync(Composition clip, string work, string output, Source? source,
        string[] metadata, IProgress<ExportProgress>? progress, CancellationToken token)
    {
        double duration = clip.Seconds + (source?.Duration ?? 0);
        var filters = CardFilters(clip);
        var args = CardInputs(clip, duration);
        args.AddRange(["-i", clip.Sound]);
        var videoMap = "[cards]";
        if (source is not null)
        {
            args.AddRange(["-i", source.File]);
            filters.Add($"[4:v:0]setpts=PTS-STARTPTS+{N(clip.Seconds + source.VideoDelay)}/TB,format=yuv420p,setsar=1[clip]");
            filters.Add($"[cards][clip]{Overlay}[video]");
            videoMap = "[video]";
        }
        AddSoundFilters(filters, clip, source, 3, 4);
        var graph = Path.Combine(work, "intro-filters.txt");
        await File.WriteAllTextAsync(graph, string.Join(";\n", filters), new UTF8Encoding(false), token);
        args.AddRange(["-/filter_complex", graph, "-map", videoMap, "-map", "[audio]", "-map_metadata", source is null ? "-1" : "4",
            "-c:v", "libopenh264", "-b:v", Bitrate(clip, source), "-pix_fmt", "yuv420p", "-r", clip.Rate,
            "-c:a", "aac", "-b:a", "192k", "-t", N(duration), "-movflags", "+faststart+use_metadata_tags"]);
        args.AddRange(metadata);
        if (progress is not null) args.AddRange(["-progress", "pipe:1", "-nostats"]);
        args.AddRange(["-f", "mp4", output]);
        await VideoRuntime.RunAsync(false, args, token, ProgressLines(progress, "SongClip.Intro.Encoding", duration));
    }

    private static async Task VerifyAsync(Composition clip, string output, Source? source, string? stamp, bool copied,
        CancellationToken token)
    {
        double duration = clip.Seconds + (source?.Duration ?? 0);
        var actual = await DescribeAsync(output, token);
        if (actual.Width != clip.Width || actual.Height != clip.Height || Math.Abs(actual.Fps - clip.Fps) > .001 ||
            actual.Channels != OutputChannels(source) ||
            Math.Abs(actual.Duration - duration) > Math.Max(.06, 1.5 / clip.Fps))
            throw new InvalidDataException("SongClip.Intro.ExportInvalid");
        if (source is not null && (actual.Tags.GetValueOrDefault("LOPATA_INTRO") != stamp ||
            actual.Tags.GetValueOrDefault("LOPATA_VIDEO") != source.Tags.GetValueOrDefault("LOPATA_VIDEO") ||
            copied && (actual.Frames != clip.Frames + source.Frames || actual.DecoderHash != source.DecoderHash)))
            throw new InvalidDataException("SongClip.Intro.ExportInvalid");
    }

    private static int OutputChannels(Source? source) => source is { Channels: > 0 } ? source.Channels : 2;

    private static string Bitrate(Composition clip, Source? source) =>
        ((long)Math.Clamp(Math.Max(source?.Bitrate ?? 0, clip.Width * (double)clip.Height * clip.Fps * .2), 2_000_000, 90_000_000))
        .ToString(CultureInfo.InvariantCulture);

    private static Action<string>? ProgressLines(IProgress<ExportProgress>? progress, string stage, double duration) =>
        progress is null ? null : line =>
        {
            const string marker = "out_time_us=";
            if (line.StartsWith(marker, StringComparison.Ordinal) &&
                long.TryParse(line.AsSpan(marker.Length), CultureInfo.InvariantCulture, out var time))
                progress.Report(new(stage, Math.Clamp(time / 1e6 / duration, 0, .99)));
        };

    private static async Task<Source> DescribeAsync(string path, CancellationToken token)
    {
        using var probe = JsonDocument.Parse(await VideoRuntime.RunAsync(true,
            ["-v", "error", "-show_streams", "-show_format", "-show_data_hash", "sha256", "-of", "json", path], token));
        var root = probe.RootElement;
        var format = root.GetProperty("format");
        var streams = root.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(s => StreamType(s) == "video");
        var audio = streams.FirstOrDefault(s => StreamType(s) == "audio");
        if (video.ValueKind == JsonValueKind.Undefined)
            throw new InvalidDataException("SongClip.Intro.ExportInvalid");
        var rate = video.GetProperty("avg_frame_rate").GetString() ?? "";
        var ratio = rate.Split('/');
        if (ratio.Length != 2 || !int.TryParse(ratio[0], out int numerator) || !int.TryParse(ratio[1], out int denominator)
            || numerator <= 0 || denominator <= 0)
            throw new InvalidDataException("SongClip.Intro.ExportInvalid");
        double fps = (double)numerator / denominator;
        double duration = Number(format, "duration");
        int width = video.GetProperty("width").GetInt32(), height = video.GetProperty("height").GetInt32();
        if (fps > 1000 || duration <= 0 || width < 2 || height < 2 || width % 2 != 0 || height % 2 != 0)
            throw new InvalidDataException("SongClip.Intro.ExportInvalid");
        double videoStart = Number(video, "start_time");
        int channels = audio.ValueKind == JsonValueKind.Undefined ? 0 : audio.GetProperty("channels").GetInt32();
        double audioStart = channels > 0 ? Number(audio, "start_time") : videoStart;
        double origin = Math.Min(videoStart, audioStart);
        string encoder = video.TryGetProperty("tags", out var videoTags) ? Text(videoTags, "encoder") : "";
        return new(path, width, height, $"{numerator}/{denominator}", fps, duration,
            videoStart - origin, channels, audioStart - origin, Number(video, "bit_rate"), AudioConversionMetadata.ProbeTags(root),
            Text(video, "codec_name"), Text(video, "extradata_hash"), encoder, Text(video, "time_base"), (long)Number(video, "nb_frames"));
    }

    private static string? StreamType(JsonElement stream) => stream.GetProperty("codec_type").GetString();
    private static string Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) ? value.GetString() ?? "" : "";
    private static double Number(JsonElement item, string property) => item.TryGetProperty(property, out var value) &&
        double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number) ? number : 0;
    private static string N(double value) => value.ToString("0.#########", CultureInfo.InvariantCulture);

    private static void WriteCard(string path, int width, int height, Action<SKCanvas> draw)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque))
            ?? throw new IOException("SongClip.Intro.ExportInvalid");
        var canvas = surface.Canvas;
        canvas.Clear(ClipTitleCards.Background);
        float scale = Math.Min((float)width / SceneRenderer.Width, (float)height / SceneRenderer.Height);
        canvas.Translate((width - SceneRenderer.Width * scale) / 2, (height - SceneRenderer.Height * scale) / 2);
        canvas.Scale(scale);
        draw(canvas);
        using var image = surface.Snapshot();
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        using var stream = File.Create(path);
        png.SaveTo(stream);
    }

    private static async Task RemoveDirectoryAsync(DirectoryInfo directory)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try { directory.Delete(recursive: true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // WPF can release the native decoder after the UI has already closed it.
                await Task.Delay(TimeSpan.FromMilliseconds(250 * (attempt + 1))).ConfigureAwait(false);
            }
        }
        OwnedProcessRegistry.Log("song_clip_intro_cleanup_pending", "SongClip");
    }
}
