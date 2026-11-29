using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal static partial class ProfessionalImageTransform
{
    private static byte SampleReplacement(LayerSource raster, byte[] coverage, double x, double y, Span<byte> dest)
    {
        var px = (int)x;
        var py = (int)y;
        var tx = x - px;
        var ty = y - py;
        var tl = py * raster.Width + px;
        var tr = px + 1 < raster.Width ? tl + 1 : tl;
        var bl = py + 1 < raster.Height ? tl + raster.Width : tl;
        var br = py + 1 < raster.Height ? tr + raster.Width : tr;
        var a = coverage[tl] * (1 - tx) * (1 - ty);
        var b = coverage[tr] * tx * (1 - ty);
        var c = coverage[bl] * (1 - tx) * ty;
        var d = coverage[br] * tx * ty;
        var weight = a + b + c + d;
        var mask = (byte)Math.Clamp(Math.Round(weight), 0, 255);
        if (mask == 0) { dest.Clear(); return 0; }
        var bytes = raster.Pixels;
        tl *= 4;
        tr *= 4;
        bl *= 4;
        br *= 4;
        a *= bytes[tl + 3];
        b *= bytes[tr + 3];
        c *= bytes[bl + 3];
        d *= bytes[br + 3];
        var alpha = a + b + c + d;
        dest[3] = (byte)Math.Clamp(Math.Round(alpha / weight), 0, 255);
        if (dest[3] == 0) { dest.Clear(); return mask; }
        for (var i = 0; i < 3; i++)
            dest[i] = (byte)Math.Clamp(Math.Round((bytes[tl + i] * a + bytes[tr + i] * b +
                bytes[bl + i] * c + bytes[br + i] * d) / alpha), 0, 255);
        return mask;
    }

    internal static void Mix(ReadOnlySpan<byte> from, ReadOnlySpan<byte> to, double amount, Span<byte> dest)
    {
        var a = from[3] * (1 - amount);
        var b = to[3] * amount;
        var alpha = a + b;
        dest[3] = (byte)Math.Round(alpha);
        if (dest[3] == 0) { dest.Clear(); return; }
        for (var i = 0; i < 3; i++)
            dest[i] = (byte)Math.Clamp(Math.Round((from[i] * a + to[i] * b) / alpha), 0, 255);
    }

    private static void SmoothPixel(LayerSource raster, byte[]? coverage, int x, int y, double influence, Span<byte> dest)
    {
        var index = y * raster.Width + x;
        if (dest[3] == 0 || coverage?[index] == 0) return;
        var pixels = raster.Pixels;
        ReadOnlySpan<int> neighbours =
        [
            x > 0 ? index - 1 : index,
            x + 1 < raster.Width ? index + 1 : index,
            y > 0 ? index - raster.Width : index,
            y + 1 < raster.Height ? index + raster.Width : index
        ];
        double blue = dest[0] * 2, green = dest[1] * 2, red = dest[2] * 2, total = 2;
        foreach (var neighbour in neighbours)
        {
            if (neighbour == index || coverage?[neighbour] == 0) continue;
            var source = pixels.AsSpan(neighbour * 4, 4);
            var difference = Math.Max(Math.Abs(source[0] - dest[0]),
                Math.Max(Math.Abs(source[1] - dest[1]), Math.Abs(source[2] - dest[2])));
            var weight = source[3] / 255d * (coverage?[neighbour] ?? 255) / (255d * (1 + difference / 36d));
            blue += source[0] * weight;
            green += source[1] * weight;
            red += source[2] * weight;
            total += weight;
        }
        dest[0] = Smooth(dest[0], blue);
        dest[1] = Smooth(dest[1], green);
        dest[2] = Smooth(dest[2], red);

        byte Smooth(byte color, double neighbours) =>
            (byte)Math.Clamp(Math.Round(color + (neighbours / total - color) * influence), 0, 255);
    }
}
