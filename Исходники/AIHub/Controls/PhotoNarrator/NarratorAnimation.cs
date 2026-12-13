using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using AIHub.Services.PhotoNarrator;

namespace AIHub.Controls.PhotoNarrator;

internal sealed record NarratorPatch(Rect Box, CroppedBitmap[] Frames);

internal sealed record NarratorAnimation(NarratorPatch[] Patches)
{
    internal static async Task<NarratorAnimation> PrepareAsync(PhotoNarratorSession session, NarratorImage image,
        JsonElement annotation, CancellationToken token)
    {
        var atlas = Directory.CreateDirectory(Path.Combine(session.Folder, "atlas-" + Guid.NewGuid().ToString("N"))).FullName;
        try
        {
            var proof = await PhotoNarratorRuntime.CallAsync(session.Folder,
                new { mode = "atlas", image = image.Path, annotation, atlas }, session.Log, token);
            return await Task.Run(() => new NarratorAnimation(proof.GetProperty("features").EnumerateArray().Select(Read).ToArray()), token);
        }
        finally { PhotoNarratorRuntime.Clean(atlas); }
    }

    private static NarratorPatch Read(JsonElement result)
    {
        using var stream = File.OpenRead(result.GetProperty("path").GetString()!);
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        bitmap.EndInit();
        bitmap.Freeze();
        var box = result.GetProperty("box");
        var size = result.GetProperty("size");
        var w = size[0].GetInt32();
        var h = size[1].GetInt32();
        var columns = result.GetProperty("columns").GetInt32();
        var frames = Enumerable.Range(0, result.GetProperty("count").GetInt32()).Select(i =>
        {
            var frame = new CroppedBitmap(bitmap, new Int32Rect(i % columns * w, i / columns * h, w, h));
            frame.Freeze();
            return frame;
        }).ToArray();
        return new(new Rect(box[0].GetInt32(), box[1].GetInt32(), box[2].GetInt32(), box[3].GetInt32()), frames);
    }
}
