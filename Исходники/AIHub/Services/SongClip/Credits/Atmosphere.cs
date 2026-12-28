using SkiaSharp;
using static System.Math;
using static AIHub.Services.SongClip.Credits.CreditRenderer;

namespace AIHub.Services.SongClip.Credits;


sealed class Atmosphere : IDisposable
{
    readonly SKBitmap scene = Blank();
    readonly record struct Drop(int X, float Start, float Velocity, int Width, int Beam, float Flux, float Phase);
    readonly List<Drop> mist = [];
    readonly SKPaint p = new() { IsAntialias = true };
    readonly SKBitmap tiny = new(W / 4, H / 4, SKColorType.Bgra8888, SKAlphaType.Premul);
    readonly SKCanvas sampler;
    readonly SKBitmap soft = new(W / 4, H / 4, SKColorType.Bgra8888, SKAlphaType.Premul);
    readonly SKCanvas spread;
    readonly SKPaint add = new() { BlendMode = SKBlendMode.Plus };
    readonly SKPaint wide = new() { ImageFilter = SKImageFilter.CreateBlur(8, 8), Color = SKColors.White.WithAlpha(84), BlendMode = SKBlendMode.Plus };
    readonly SKPaint fine = new() { ImageFilter = SKImageFilter.CreateBlur(1.7f, 1.7f), Color = SKColors.White.WithAlpha(98), BlendMode = SKBlendMode.Plus };
    readonly SKSamplingOptions linear = new(SKFilterMode.Linear);
    readonly SKRect viewport = new(0, 0, W, H);
    static double Sq(double x) => x * x;
    public Atmosphere()
    {
        sampler = new(tiny);
        spread = new(soft);
        var rnd = new Random(4931);
        var data = scene.GetPixelSpan();
        double[] col = new double[W]; double[] edge = new double[W];
        for (int x = 0; x < W; x++)
        {
            double dist = Abs(x - W / 2d) / (W * .5);
            col[x] = Exp(-Sq(dist / .59)); edge[x] = Exp(-Sq((dist - .85) / .32));
        }
        // Low-light atmosphere with a cool centre, shallow pools of emerald at the edges.
        for (int y = 0; y < H; y++)
        {
            var yt = Exp(-Sq((y - 536) / 304d)); var border = .28 + Sq((y - 540) / 534d) * .86;
            for (int x = 0; x < W; x++)
            {
                var a = data.Slice((y * W + x) * 4, 4);
                var z = col[x] * yt; var e = edge[x] * border; var d = rnd.NextDouble() * 2 - 1;
                a[0] = (byte)(4 + 11 * z + 5 * e + d);
                a[1] = (byte)(6 + 16 * z + 8 * e + d);
                a[2] = (byte)(1 + 2 * z + 1.4 * e + .6 * d);
                a[3] = 255;
            }
        }
        scene.SetImmutable();
        // Distant single pixels descend far behind the text, clearer at the periphery.
        for (int i = 0; i < 420; i++)
        {
            int x = rnd.Next(W / 6) * 6;
            float w = (float)rnd.NextDouble();
            float rate = (float)(.45 + 5.9 * Pow(w, 2));
            float flux = (float)(.14 + Pow(rnd.NextDouble(), 2) * .85);
            mist.Add(new(x, rnd.Next(H + 270), rate, 1 + (int)(3.3 * w), rnd.Next(3, 14), flux, rnd.Next(65)));
        }
    }
    public void Begin(SKCanvas c, int frame)
    {
        c.DrawBitmap(scene, 0, 0);
        foreach (var m in mist)
        {
            float y = (m.Start + frame * m.Velocity) % (H + 270) - 30;
            if (y < 0 || y > H + 170) continue;
            float x = m.X, w = m.Width;
            double v = 1 - Exp(-Sq((x - W / 2) / 650f) - Sq((y - 540) / 460f));
            double f = m.Flux * (.75 + .25 * Sin(m.Phase + frame * .035)) * (.21 + .79 * v);
            int i = (int)Round(92 * f); p.Color = new SKColor(48, 236, 145, (byte)i);
            c.DrawRect(x, y, w, w + 1, p);
            for (int k = 1; k < m.Beam; k++)
            {
                if ((k + m.X) % 4 == 2) continue;
                int a = (int)(i * (1.0 - k / (double)m.Beam) * .48);
                if (a < 2) continue;
                p.Color = new SKColor(8, 216, 103, (byte)a);
                c.DrawRect(x, y - k * (w + 4), w, w, p);
            }
            if (f > .37 && m.Width >= 3)
            {
                p.Color = new SKColor(8, 135, 86, (byte)(21 * f)); c.DrawRect(x + .5f, y - 79, 1, 80, p);
            }
        }
        c.Flush();
    }
    public void Finish(SKCanvas c, SKBitmap light, int t, int count)
    {
        sampler.Clear(SKColors.Transparent);
        using var f = SKImage.FromBitmap(light);
        sampler.DrawImage(f, new SKRect(0, 0, W / 4, H / 4), linear); sampler.Flush();
        using var e = SKImage.FromBitmap(tiny);
        spread.Clear(SKColors.Transparent); spread.DrawImage(e, 0, 0, linear, wide); spread.DrawImage(e, 0, 0, linear, fine); spread.Flush();
        using var b = SKImage.FromBitmap(soft);
        c.DrawImage(b, viewport, linear, add);
        c.DrawImage(f, 0, 0);
        double show = Clamp(Min((t + 1) / 7d, (count - 1 - t) / 14d), 0, 1);
        if (show < 1)
        {
            p.Color = SKColors.Black.WithAlpha((byte)Round(255 * (1 - show * show * (3 - 2 * show))));
            c.DrawRect(viewport, p);
        }
        c.Flush();
    }
    public void Dispose()
    {
        scene.Dispose(); p.Dispose(); sampler.Dispose(); tiny.Dispose(); wide.Dispose(); fine.Dispose(); spread.Dispose(); soft.Dispose(); add.Dispose();
    }
}
