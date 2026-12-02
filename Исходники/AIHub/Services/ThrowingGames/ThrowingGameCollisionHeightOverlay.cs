using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameCollisionHeightOverlay
{
    internal static BitmapSource Apply(BitmapSource baseMap, ThrowingGameCollisionHeightmap map, CancellationToken token)
    {
        var corrections = map.Corrections;
        if (corrections.IsEmpty) return baseMap;
        var width = baseMap.PixelWidth;
        var height = baseMap.PixelHeight;
        var raster = new FormatConvertedBitmap(baseMap, PixelFormats.Bgra32, null, 0);
        var stride = checked(width * 4);
        var pixels = new byte[checked(stride * height)];
        raster.CopyPixels(pixels, stride, 0);
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = (int)((y + .5) * map.Height / height) * map.Width;
            for (var x = 0; x < width; x++)
            {
                var index = row + (int)((x + .5) * map.Width / width);
                var kind = corrections[index];
                if (kind == 0) continue;
                var pixel = y * stride + x * 4;
                var (blue, green, red, alpha) = kind == 2 || map.Heights[index] > 0
                    ? (121, 152, 31, kind == 2 ? 127 : 105) : (145, 78, 46, 119);
                pixels[pixel] = Blend(pixels[pixel], blue, alpha);
                pixels[pixel + 1] = Blend(pixels[pixel + 1], green, alpha);
                pixels[pixel + 2] = Blend(pixels[pixel + 2], red, alpha);
            }
        }
        var overlay = BitmapSource.Create(width, height, baseMap.DpiX, baseMap.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        overlay.Freeze();
        return overlay;
    }

    private static byte Blend(int original, int tint, int alpha) =>
        (byte)((original * (255 - alpha) + tint * alpha + 127) / 255);
}
