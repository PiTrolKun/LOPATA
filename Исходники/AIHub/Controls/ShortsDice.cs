using System.Diagnostics;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace AIHub.Controls;

// The rack renders only six small cubes. It never requests another random seed or touches the video.
internal sealed class ShortsDice : FrameworkElement
{
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly Stopwatch _clock = new();
    private string _digits = "";
    private static readonly Brush Front = Paint(244, 247, 255), Side = Paint(145, 167, 209), Top = Paint(202, 217, 245),
        Ink = Paint(28, 53, 101), Accent = Paint(200, 57, 49), Empty = Paint(125, 141, 168);
    private static Brush Paint(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    internal ShortsDice()
    {
        Width = 342;
        Height = 68;
        _timer.Tick += (_, _) =>
        {
            if (_clock.Elapsed.TotalSeconds >= 1.25 || !IsVisible) _timer.Stop();
            InvalidateVisual();
        };
        Unloaded += (_, _) => _timer.Stop();
    }

    internal void Show(string digits, bool animate)
    {
        _digits = digits;
        _timer.Stop();
        if (animate && digits.Length == 6 && IsVisible && SystemParameters.ClientAreaAnimation &&
            (RenderCapability.Tier >> 16) >= 2 && RenderOptions.ProcessRenderMode != System.Windows.Interop.RenderMode.SoftwareOnly)
        {
            _clock.Restart();
            _timer.Start();
            _ = Task.Run(Rattle);
        }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var seconds = _timer.IsEnabled ? _clock.Elapsed.TotalSeconds : 2;
        for (int i = 0; i < 6; i++)
        {
            double left = Math.Clamp(1 - seconds / (.74 + i * .095), 0, 1);
            double a = .24 + left * left * 4 * Math.PI;
            double b = .21 + left * left * 2 * Math.PI;
            double x = 28.5 + 57 * i;
            double y = 38 - 13 * left * Math.Abs(Math.Sin(4 * Math.PI * left));
            var face = _digits.Length == 6 ? _digits[i] - '0' : 0;
            int side = face is 1 or 6 ? 2 : 1, top = face is 3 or 4 ? 2 : 3;
            double r = 19 - 3 * left;
            // Orthographic projection. Each face is drawn in its local axes, including its pips.
            var u = new Vector(r * Math.Cos(a), r * Math.Sin(a) * Math.Sin(b));
            var v = new Vector(0, r * Math.Cos(b));
            var w = new Vector(-r * Math.Sin(a), r * Math.Cos(a) * Math.Sin(b));
            Face(w, u, v, Math.Cos(a) * Math.Cos(b), face, Front);
            Face(u, w, v, Math.Sin(a) * Math.Cos(b), side, Side);
            Face(-v, u, w, Math.Sin(b), top, Top);

            void Face(Vector normal, Vector h, Vector k, double z, int value, Brush fill)
            {
                if (Math.Abs(z) < .001) return;
                int sign = Math.Sign(z);
                dc.PushTransform(new MatrixTransform(h.X, h.Y, k.X, k.Y, x + sign * normal.X, y + sign * normal.Y));
                dc.DrawRoundedRectangle(face == 0 ? Empty : fill, null, new Rect(-1.01, -1.01, 2.02, 2.02), .14, .14);
                if (face != 0)
                {
                    if (sign < 0) value = 7 - value;
                    void Dot(double cx, double cy) => dc.DrawEllipse(value == 1 ? Accent : Ink, null, new Point(cx, cy), .145, .145);
                    if (value % 2 == 1) Dot(0, 0);
                    if (value >= 2) { Dot(-.52, -.52); Dot(.52, .52); }
                    if (value >= 4) { Dot(.52, -.52); Dot(-.52, .52); }
                    if (value == 6) { Dot(-.52, 0); Dot(.52, 0); }
                }
                dc.Pop();
            }
        }
    }

    private static void Rattle()
    {
        try
        {
            // Short dry impacts. No external files, device changes or audio in the exported MP4.
            const int rate = 22050;
            var samples = new short[rate];
            var noise = new Random(39);
            foreach (int start in new[] { 0, 1090, 2380, 3960, 6200, 8710, 11640, 15300, 19300 })
            {
                for (int i = 0; i < 750; i++)
                    samples[start + i] = (short)(Math.Exp(-i / 122d) * (noise.Next(-3100, 3100) + 3600 * Math.Sin(i * .49)));
            }
            using var wav = new MemoryStream();
            using var writer = new BinaryWriter(wav);
            writer.Write("RIFF"u8); writer.Write(36 + samples.Length * 2); writer.Write("WAVEfmt "u8); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2);
            writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples.Length * 2);
            foreach (short sample in samples) writer.Write(sample);
            wav.Position = 0;
            using var sound = new SoundPlayer(wav);
            sound.PlaySync();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }
}
