using System.IO;
using AIHub.Services.SongClip.Credits;
using AIHub.Services.VideoEditor;
using SkiaSharp;

namespace AIHub.Services.SongClip;

internal static partial class SongClipIntro
{
    internal sealed record Artwork(bool Intro, bool Age18, CreditSequence Credits);
    private sealed record Segment(string File, double Start, double Duration, long Frames);
    private sealed record Track(string File, double Start);

    private static async Task EncodeArtAsync(Composition shape, Source? source, string destination,
        int frames, Action<Action<SKBitmap>> render, IProgress<ExportProgress>? progress, CancellationToken token)
    {
        bool hardware = source?.Encoder.EndsWith(" h264_nvenc", StringComparison.OrdinalIgnoreCase) == true;
        try { await Encode(hardware); }
        catch (VideoGenerationWorkerCrashException error) when (hardware && NvencUnavailable(error.Message))
        {
            OwnedProcessRegistry.Log("song_clip_intro_nvenc_unavailable", "SongClip");
            File.Delete(destination);
            await Encode(false);
        }

        async Task Encode(bool nvenc)
        {
            var args = new List<string>
            {
                "-nostdin", "-v", "error", "-n", "-f", "rawvideo", "-pix_fmt", "bgra",
                "-s:v", $"{CreditRenderer.W}x{CreditRenderer.H}", "-framerate", shape.Rate, "-i", "pipe:0",
                "-vf", $"scale={shape.Width}:{shape.Height}:force_original_aspect_ratio=decrease:force_divisible_by=2," +
                    $"pad={shape.Width}:{shape.Height}:(ow-iw)/2:(oh-ih)/2,setsar=1,format=yuv420p",
                "-an", "-r", shape.Rate
            };
            if (nvenc)
                args.AddRange(["-c:v", "h264_nvenc", "-preset", "p4", "-rc", "vbr", "-cq", "16", "-b:v", "0",
                    "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709"]);
            else args.AddRange(["-c:v", "libopenh264", "-b:v", Bitrate(shape, source)]);
            args.AddRange(["-f", "mp4", destination]);
            var info = VideoRuntime.Info(false, args);
            info.RedirectStandardInput = true;
            using var process = OwnedProcessRegistry.Shared.Start(info, "SongClip.Credits");
            var stderr = process.StandardError.ReadToEndAsync();
            var stdout = process.StandardOutput.ReadToEndAsync();
            using var cancel = token.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(true); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            });
            Exception? failure = null;
            try
            {
                await Task.Run(() =>
                {
                    using var pipe = process.StandardInput.BaseStream;
                    int count = 0;
                    render(bitmap =>
                    {
                        token.ThrowIfCancellationRequested();
                        pipe.Write(bitmap.GetPixelSpan());
                        if (++count % 12 == 0) progress?.Report(new("SongClip.Credits.Rendering", count / (double)frames));
                    });
                    if (count != frames) throw new InvalidDataException("SongClip.Intro.ExportInvalid");
                });
            }
            catch (Exception error) { failure = error; }
            await process.WaitForExitAsync(CancellationToken.None);
            await stdout;
            string diagnostic = await stderr;
            token.ThrowIfCancellationRequested();
            if (process.ExitCode != 0)
                throw VideoGenerationWorkerCrashException.FromExit(process.ExitCode, "VideoEditor.RuntimeFailed: " + diagnostic);
            if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }

    private static int FrameCount(int logical, double fps) => (int)Math.Ceiling(logical * fps / CreditRenderer.Fps - 1e-8);

    private static Action<SKBitmap> AdaptFps(Action<SKBitmap> send, double fps)
    {
        int logical = 0, emitted = 0;
        return bitmap =>
        {
            int target = FrameCount(++logical, fps);
            while (emitted < target) { send(bitmap); emitted++; }
        };
    }

    private static void DrawOpening(Composition cards, bool neon, Action<SKBitmap> send)
    {
        if (neon) Neon.Render(AdaptFps(send, cards.Fps));
        int brand = (int)Math.Round(cards.BrandSeconds * cards.Fps);
        Still(cards.Brand, brand);
        Still(cards.Card, cards.Frames - brand);
        void Still(string file, int frames)
        {
            using var bitmap = SKBitmap.Decode(file) ?? throw new InvalidDataException("SongClip.Intro.ExportInvalid");
            using var buffer = CreditRenderer.Blank();
            using var canvas = new SKCanvas(buffer);
            canvas.DrawBitmap(bitmap, 0, 0);
            canvas.Flush();
            for (int i = 0; i < frames; i++) send(buffer);
        }
    }
}
