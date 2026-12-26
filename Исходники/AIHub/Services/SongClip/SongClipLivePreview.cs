using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;

namespace AIHub.Services.SongClip;

internal enum SongClipPreviewKind { Deno, Scene, Card, Transition, Background }
internal sealed record SongClipPreviewFrame(BitmapSource Image, SongClipPreviewKind Kind, int Scene, int Pass, int Step, int Steps);

internal static class SongClipLivePreview
{
    private const string DenoPrefix = "@deno-preview ";
    private const string Prefix = "@song-clip-preview ";

    internal static string[]? WorkerArguments(string tools, string script, string? action, string request)
    {
        if (action is null && script is (SongClipDeno.Worker or SongClipDeno.AcceleratedWorker or SongClipDeno.TurboWorker
            or SongClipDeno.SceneTurboWorker or SongClipDenoCodecOpsd.Worker or SongClipUltra.Worker or SongClipUltraImprovements.Worker))
            return [Path.Combine(tools, "song_clip_deno_preview.py"), script, request];

        var supported = script == "song_clip_geek.py" ? action is "--cards" or "--run" or null
            : action is null && script is ("song_clip_motion.py" or "song_clip_montage.py" or "song_clip_glitch.py" or "h3_worker.py");
        return supported ? [Path.Combine(tools, "song_clip_live_preview.py"), script, action ?? "--run", request] : null;
    }

    internal static async Task VerifyAsync(string tools, string adapter, CancellationToken token)
    {
        var deno = adapter == "song_clip_deno_preview.py";
        var resource = deno ? "AIHub.SongClip.DenoPreviewWorker" : "AIHub.SongClip.LivePreviewWorker";
        using var source = typeof(SongClipLivePreview).Assembly.GetManifestResourceStream(resource)
            ?? throw new InvalidDataException("Missing SongClip preview adapter.");
        var file = new PinnedTreeFile(adapter, source.Length, Convert.ToHexString(SHA256.HashData(source)));
        await RuntimeFileAudit.VerifyAsync(deno ? "SongClip.Deno.PreviewAdapter" : "SongClip.LivePreviewAdapter", tools,
            ApplicationBuildVersion.Value, [file], token);
    }

    internal static bool TryRead(string line, Action<SongClipPreviewFrame>? report)
    {
        var deno = line.StartsWith(DenoPrefix, StringComparison.Ordinal);
        if (!deno && !line.StartsWith(Prefix, StringComparison.Ordinal)) return false;
        if (report is null || line.Length > 34 * 1024) return true;
        try
        {
            using var document = JsonDocument.Parse(line.AsMemory(deno ? DenoPrefix.Length : Prefix.Length));
            var frame = document.RootElement;
            SongClipPreviewKind? kind = deno ? SongClipPreviewKind.Deno : frame.GetProperty("kind").GetString() switch
            {
                "scene" => SongClipPreviewKind.Scene,
                "card" => SongClipPreviewKind.Card,
                "transition" => SongClipPreviewKind.Transition,
                "background" => SongClipPreviewKind.Background,
                _ => null
            };
            var scene = frame.GetProperty("scene").GetInt32();
            var pass = frame.GetProperty("pass").GetInt32();
            var step = frame.GetProperty("step").GetInt32();
            var steps = frame.GetProperty("steps").GetInt32();
            if (kind is null || scene < 1 || pass < 1 || step < 1 || step > steps) return true;
            var jpeg = frame.GetProperty("jpeg").GetBytesFromBase64();
            if (jpeg.Length is < 4 or > 24 * 1024) return true;
            using var stream = new MemoryStream(jpeg, writable: false);
            var image = new JpegBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad)
                .Frames[0];
            if (image.PixelWidth is < 1 or > 256 || image.PixelHeight is < 1 or > 256) return true;
            image.Freeze();
            report(new(image, kind.Value, scene, pass, step, steps));
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException
            or FormatException or ArgumentException or NotSupportedException or IOException
            or System.Runtime.InteropServices.COMException) { }
        return true;
    }
}
