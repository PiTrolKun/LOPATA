using SkiaSharp;
using static System.Math;
using static AIHub.Services.SongClip.Credits.CreditRenderer;

namespace AIHub.Services.SongClip.Credits;


sealed class Rain : IDisposable
{
    const int Cell = 4;
    readonly record struct Pixel(int X, int Y, float Start, float Landing, float Heat, float Alpha, int Length);
    readonly List<Pixel> lights = [];
    public readonly int start, end, fall, build;
    public const int Motion = 19;
    readonly SKBitmap lettering;
    readonly SKImage still;
    static readonly SKSamplingOptions linear = new(SKFilterMode.Linear);
    public Rain(SKBitmap letters, Slate s, int index, int time)
    {
        lettering = letters;
        lettering.SetImmutable();
        still = SKImage.FromBitmap(lettering);
        start = time; fall = time + s.Interval; end = fall + Motion; build = s.Build;
        var px = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, uint>(letters.GetPixelSpan());
        Random r = new(709407 + index * 11);
        for (int x = 0; x < W; x += Cell)
        {
            double column = r.NextDouble(), swish = r.NextDouble();
            double d = .5 + .5 * Sin(index * 1.03 + x * .018);
            for (int y = 0; y < H; y += Cell)
            {
                int sum = 0;
                for (int j = 0; j < Cell; j++) for (int i = 0; i < Cell; i++) sum += (int)(px[(y + j) * W + x + i] >> 24);
                if (sum == 0) continue;
                double u = r.NextDouble();
                // Most of a name lands early. Sparse late pixels close the last gaps.
                double first = Max(0, .28 * (column * column) + .09 * d + .09 * swish + .13 * u - .095);
                double flight = (.34 + .1 * (y - 535) / 400.0 + .11 * r.NextDouble()) * Min(1.0, 39.0 / s.Build);
                double last = first + flight;
                if (r.NextDouble() < .11) last += .09 + .38 * r.NextDouble();
                last = Clamp(last, .24, 1);
                first = Max(0, last - flight);
                lights.Add(new(x, y, (float)(first * build), (float)(last * build),
                    (float)r.NextDouble(), .25f + .75f * sum / (255 * Cell * Cell), r.Next(3, 14)));
            }
        }
        // Keep the hold locked to the actual completion of the group.
        if (lights.Count == 0) return;
        var j0 = lights.Count / 2; lights[j0] = lights[j0] with { Start = build * .63f, Landing = build };
    }
    static void Radiant(Span<byte> p, int brightness, int hot)
    {
        int v = brightness;
        p[0] = (byte)Min(255, p[0] + ((v * (163 + hot / 3)) >> 8));
        p[1] = (byte)Min(255, p[1] + v);
        p[2] = (byte)Min(255, p[2] + ((v * (21 + hot / 2)) >> 8));
        p[3] = (byte)Min(255, p[3] + v);
    }
    static void Beam(Span<byte> dst, Pixel p, float t)
    {
        float u = (t - p.Start) / (p.Landing - p.Start);
        float yy = (p.Y + Cell) * u * (.62f + .38f * u) - Cell;
        int y = (int)Round(yy);
        int size = p.Heat > .77f ? 4 : p.Heat > .26f ? 3 : 2;
        int x = p.X + (4 - size) / 2;
        int value = (int)((135 + 120 * p.Heat) * p.Alpha);
        int trail = (int)(value * (.23f + .58f * p.Heat));
        int hot = (int)(255 * p.Heat);
        for (int k = 0; k < p.Length; k++)
        {
            int top = y - k * 6;
            if (top + size <= 0) break;
            if (k > 0 && (p.X / 4 + p.Y / 8 + k) % 5 == 1) continue;
            int power = k == 0 ? value : trail * (p.Length - k) * (p.Length - k) / (p.Length * p.Length);
            if (power < 3) continue;
            int wide = (k < 3) ? size : Max(1, size - 1);
            for (int j = Max(0, top); j < top + wide; j++)
            {
                var a = dst.Slice(4 * (j * W + x));
                for (int i = 0; i < wide; i++) Radiant(a.Slice(i * 4), power, k == 0 ? hot : 0);
            }
        }
        if (p.Heat > .78f)
        {
            for (int j = Max(0, y - p.Length * 7); j < y; j++)
                Radiant(dst.Slice(4 * (j * W + x + 1)), value / 5, 0);
        }
    }
    public void Render(SKCanvas canvas, SKBitmap overlay, int frame)
    {
        int f = frame - start;
        if (f < 0 || frame >= end) return;
        if (frame >= fall)
        {
            double t = frame - fall + 1;
            double offset(double a) => 970 * Pow(a / Motion, 2.38);
            int steps = t < 7 ? 1 : 6;
            using var alpha = new SKPaint { BlendMode = SKBlendMode.Plus, Color = SKColors.White.WithAlpha((byte)(255 / steps)) };
            for (int j = 0; j < steps; j++)
            {
                float y = (float)offset(t - (j + .5) / steps * .31);
                canvas.DrawImage(still, 0, y, linear, alpha);
            }
            canvas.Flush(); return;
        }
        if (f >= build) { canvas.DrawImage(still, 0, 0); canvas.Flush(); return; }
        canvas.Flush();
        var dst = overlay.GetPixelSpan(); var src = lettering.GetPixelSpan();
        foreach (var p in lights)
        {
            if (f < p.Start || f >= p.Landing) continue;
            Beam(dst, p, f);
        }
        // Drop in the corresponding real fragment of the glyph including antialias coverage.
        foreach (var p in lights)
        {
            if (f < p.Landing) continue;
            float age = f - p.Landing;
            var glow = Min(1, age / 3.5f);
            for (int j = 0; j < Cell; j++)
            {
                var pos = 4 * ((p.Y + j) * W + p.X);
                for (int i = 0; i < Cell; i++, pos += 4)
                {
                    var a = src.Slice(pos, 4);
                    var b = dst.Slice(pos, 4);
                    int v = a[3]; if (v == 0) continue;
                    b[0] = (byte)Min(255, (int)(a[0] * glow + v * .63f * (1 - glow)) + b[0] * (255 - v) / 255);
                    b[1] = (byte)Min(255, (int)(a[1] * glow + v * (1 - glow)) + b[1] * (255 - v) / 255);
                    b[2] = (byte)Min(255, (int)(a[2] * glow + v * .26f * (1 - glow)) + b[2] * (255 - v) / 255);
                    b[3] = (byte)(v + b[3] * (255 - v) / 255);
                }
            }
        }
        overlay.NotifyPixelsChanged();
    }
    public void Dispose() { still.Dispose(); lettering.Dispose(); }
}
