using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameProjectileTextureCoverage
{
    internal static BitmapSource Fill(BitmapSource image, bool wood, bool atlas, CancellationToken token = default)
    {
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var count = width * height;
        var pixels = new byte[count * 4];
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        converted.CopyPixels(pixels, width * 4, 0);
        var sourceIndex = new int[count];
        Array.Fill(sourceIndex, -1);
        var queue = new int[count];
        var mean = new byte[3];
        var length = Seed(restrictToSurfaces: atlas);
        if (length == 0 && atlas) length = Seed(restrictToSurfaces: false);
        if (length == 0)
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = wood ? (byte)78 : (byte)152;
                pixels[i + 1] = wood ? (byte)122 : (byte)151;
                pixels[i + 2] = wood ? (byte)158 : (byte)150;
                pixels[i + 3] = 255;
            }
        }

        var seedCount = length;
        var fadeDistance = Math.Max(4, Math.Min(width, height) / 18d);
        for (var head = 0; seedCount < count && head < length; head++)
        {
            if ((head & 4095) == 0) token.ThrowIfCancellationRequested();
            var index = queue[head];
            var column = index % width;
            if (column > 0) Copy(index, index - 1);
            if (column + 1 < width) Copy(index, index + 1);
            if (index >= width) Copy(index, index - width);
            if (index + width < count) Copy(index, index + width);
        }

        var filled = BitmapSource.Create(width, height, image.DpiX, image.DpiY, PixelFormats.Bgr32, null, pixels, width * 4);
        filled.Freeze();
        return filled;

        int Seed(bool restrictToSurfaces)
        {
            var tail = 0;
            var totals = new long[3];
            for (var index = 0; index < count; index++)
            {
                if ((index & 4095) == 0) token.ThrowIfCancellationRequested();
                var offset = index * 4;
                var guideColor = atlas && pixels[offset] >= 175 && pixels[offset + 1] <= 65 && pixels[offset + 2] >= 205;
                if (pixels[offset + 3] < 235 || guideColor) continue;
                if (restrictToSurfaces && !ThrowingGameProjectileAtlas.IsSurface(
                    new((index % width + .5) / width, (index / width + .5) / height), wood)) continue;
                for (var channel = 0; channel < totals.Length; channel++) totals[channel] += pixels[offset + channel];
                pixels[offset + 3] = 255;
                sourceIndex[index] = index;
                queue[tail++] = index;
            }
            if (tail > 0)
                for (var channel = 0; channel < mean.Length; channel++) mean[channel] = (byte)(totals[channel] / tail);
            return tail;
        }

        void Copy(int from, int to)
        {
            if (sourceIndex[to] >= 0) return;
            var seed = sourceIndex[from];
            sourceIndex[to] = seed;
            var distance = Math.Abs(seed % width - to % width) + Math.Abs(seed / width - to / width);
            // Pad UV seams with the edge color. Across large missing patches fade to the material's own average
            // so that a short textured edge does not leave streaks across an entire face.
            var weight = Math.Clamp((distance - 2) / fadeDistance, 0, 1);
            for (var channel = 0; channel < 3; channel++)
                pixels[to * 4 + channel] = (byte)Math.Round(pixels[seed * 4 + channel] * (1 - weight) + mean[channel] * weight);
            pixels[to * 4 + 3] = 255;
            queue[length++] = to;
        }
    }
}
