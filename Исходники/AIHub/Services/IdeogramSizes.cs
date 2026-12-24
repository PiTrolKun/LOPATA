namespace AIHub.Services;

// Ideogram 4.6 pipeline limits. The VAE scale is 8 and the patch size is 2.
internal static class IdeogramSizes
{
    internal const int MaximumPixels = 4096 * 4096;
    private const int Unit = 16;
    internal static readonly (int Width, int Height)[] Ratios =
        [.. ImageGenerationDimensions.Ratios, (4, 1), (1, 4), (6, 1), (1, 6)];

    internal static string Label(int w, int h)
    {
        foreach (var ratio in Ratios)
            if (Fit(ratio.Width, ratio.Height, Math.Max(w,h)) == (w,h))
                return $"{ratio.Width}:{ratio.Height}";
        return $"{w}:{h}";
    }

    internal static bool Valid(int width, int height) =>
        width is >= 256 and <= 8192 && height is >= 256 and <= 8192 &&
        width % Unit == 0 && height % Unit == 0 && width * height <= MaximumPixels &&
        Math.Max(width, height) <= 6 * Math.Min(width, height);

    internal static (int Width, int Height) Fit(int w, int h, int longest)
    {
        var ratio = Math.Min(w, h) / (double)Math.Max(w, h);
        ratio = Math.Max(1d / 6, ratio);
        int minimum = (int)Math.Ceiling(256 / ratio / Unit) * Unit;
        int side = Math.Clamp(longest / Unit * Unit, minimum, 8192);
        while (true)
        {
            var shortSide = Math.Max(256, (int)Math.Round(side * ratio / Unit) * Unit);
            if (shortSide * 6 < side) shortSide += Unit;
            if (Valid(side, shortSide)) return w >= h ? (side, shortSide) : (shortSide, side);
            side -= Unit;
        }
    }

    internal static IEnumerable<(int Width, int Height)> Options(int w, int h)
    {
        int[] sizes = [512, 768, 1024, 1280, 1536, 1920, 2048, 2560, 3072, 3840, 4096, 4608, 5120, 6144, 7168, 8192];
        return sizes.Select(side => Fit(w, h, side)).Append((Width: w, Height: h))
            .Where(s => Valid(s.Width, s.Height)).Distinct().OrderBy(s => Math.Max(s.Width, s.Height));
    }
}
