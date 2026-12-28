using SkiaSharp;
using static System.Math;
using static AIHub.Services.SongClip.Credits.CreditRenderer;

namespace AIHub.Services.SongClip.Credits;


static class Neon
{
    // Bend a single tube around each of the figures, with round polished ends.
    static SKPath Tubes()
    {
        var p = new SKPath();
        p.MoveTo(548, 426);
        p.LineTo(651, 352); p.QuadTo(665, 342, 665, 361);
        p.LineTo(665, 730);
        p.MoveTo(925, 528);
        p.CubicTo(877, 515, 839, 492, 839, 435);
        p.CubicTo(839, 380, 886, 345, 948, 345);
        p.CubicTo(1012, 345, 1056, 380, 1056, 435);
        p.CubicTo(1056, 488, 1016, 519, 960, 530);
        p.CubicTo(884, 545, 820, 564, 820, 637);
        p.CubicTo(820, 701, 874, 737, 948, 737);
        p.CubicTo(1025, 737, 1076, 699, 1076, 637);
        p.CubicTo(1076, 587, 1047, 555, 993, 541);
        p.MoveTo(1293, 423); p.LineTo(1293, 653);
        p.MoveTo(1178, 538); p.LineTo(1408, 538);
        return p;
    }

    static SKBitmap Glass(float intensity)
    {
        var b = Blank();
        using var c = new SKCanvas(b);
        c.Clear(new SKColor(3, 2, 4));
        using var tubes = Tubes();
        using var paint = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeJoin = SKStrokeJoin.Round, StrokeCap = SKStrokeCap.Round };
        float k = intensity;
        void Stroke(float width, int r, int g, int blue, float a, int blur = 0, SKBlendMode mode = SKBlendMode.SrcOver)
        {
            using var mask = blur > 0 ? SKMaskFilter.CreateBlur(SKBlurStyle.Normal, blur) : null;
            paint.MaskFilter = mask; paint.StrokeWidth = width; paint.BlendMode = mode;
            paint.Color = new SKColor((byte)Min(255, r), (byte)Min(255, g), (byte)Min(255, blue), (byte)Clamp((int)Round(a), 0, 255));
            c.DrawPath(tubes, paint);
        }
        // Light reflected from the black surface at several distances.
        Stroke(180, 146, 3, 11, 138 * k, 173, SKBlendMode.Plus);
        Stroke(73, 228, 0, 9, 147 * k, 67, SKBlendMode.Plus);
        Stroke(45, 253, 4, 0, 181 * k, 26, SKBlendMode.Plus);
        Stroke(33, 255, 1, 1, 174 * k, 12, SKBlendMode.Plus);
        Stroke(31, 83, 9, 14, 144);
        Stroke(28, 52, 4, 7, 253);
        Stroke(26, 153, 13, 16, 112);
        Stroke(23, 47, 5, 7, 255);
        Stroke(19, 31, 3, 7, 255);
        Stroke(14, 86, 22, 23, 160);
        Stroke(10, 64, 16, 17, 177);
        // Frosted red sheath, then the thin white-hot incandescent centre.
        Stroke(32, 255, 0, 2, 236 * k, 4, SKBlendMode.Plus);
        Stroke(27, 255, 11, 11, 205 * k, 2, SKBlendMode.Plus);
        Stroke(21, 253, 41, 23, 243 * k, 2, SKBlendMode.Plus);
        Stroke(16, 255, 118, 92, 203 * k, 3, SKBlendMode.Plus);
        Stroke(11, 255, 210, 188, 242 * k, 1, SKBlendMode.Plus);
        Stroke(7, 255, 237, 226, 239 * k, 1, SKBlendMode.Plus);
        Stroke(7, 255, 33, 23, 167 * k, 14, SKBlendMode.Plus);
        c.Flush();
        // Fine, stationary texture on the backdrop only.
        {
            var data = b.GetPixelSpan();
            uint s = 7;
            for (int i = 0; i < W * H; i++)
            {
                var a = data.Slice(i * 4, 4);
                s = 1664525 * s + 1013904223;
                double n = ((s >> 17) / 32768d - .5) * Min(10, 1.4 + a[2] * .08);
                a[2] = (byte)Clamp((int)Round(a[2] + n), 0, 255);
            }
        }
        return b;
    }
    public static void Render(Action<SKBitmap> send)
    {
        // Bright by frame zero. Two short dips followed by continuous light.
        using var lit = Glass(1f); using var dim = Glass(0); using var hot = Glass(1.24f);
        using var image = Blank(); using var c = new SKCanvas(image); using var p = new SKPaint();
        float[] flux = { 1, 1, 1, 1, .48f, .012f, 0, .24f, 1.24f, 1.05f, 1, 1, 1, .27f, 0, .012f, .02f, .38f, 1.24f, 1.12f, 1.04f, 1 };
        for (int i = 0; i < 4 * Fps; i++)
        {
            int j = i / 2;
            float v = j + 1 < flux.Length ? (i % 2 == 0 ? flux[j] : (flux[j] + flux[j + 1]) * .5f) : 1;
            c.DrawBitmap(v > 1 ? lit : dim, 0, 0);
            p.Color = SKColors.White.WithAlpha((byte)Round(255 * Clamp(v > 1 ? (v - 1) / .24f : v, 0, 1)));
            c.DrawBitmap(v > 1 ? hot : lit, 0, 0, p); c.Flush();
            send(image);
        }
    }
}
