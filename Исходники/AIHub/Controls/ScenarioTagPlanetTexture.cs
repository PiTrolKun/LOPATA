using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace AIHub.Controls;

internal sealed class ScenarioTagPlanetTexture
{
    internal const int Width = 4096;
    internal const int Height = 2048;

    private static readonly Typeface Typeface = new(new System.Windows.Media.FontFamily("Segoe UI"),
        FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    internal sealed record Tag(ScenarioNavigationTag Entry, string Title, Rect Area, double FontSize);

    internal IReadOnlyList<Tag> Tags { get; }
    internal BitmapSource Image { get; }

    internal ScenarioTagPlanetTexture(IReadOnlyList<ScenarioNavigationTag> tags, Func<string, string> localize, bool dark)
    {
        var foreground = new SolidColorBrush(dark ? Rgb(0xe9f3ff) : Rgb(0x182b43));
        var accent = new SolidColorBrush(dark ? Rgb(0xa6ddf7) : Rgb(0x204b70));

        var random = new Random(134091);
        var order = tags.ToArray();
        random.Shuffle(order);
        var placement = new List<Tag>(tags.Count);
        var bands = Math.Max(1, (int)Math.Round(Math.Sqrt(tags.Count * Math.PI) / 2));
        var rowHeight = Height / (double)bands;
        var circumference = Enumerable.Range(0, bands).Select(band => Math.Sin(Math.PI * (band + .5) / bands)).ToArray();
        var total = circumference.Sum();
        var cumulative = 0d;
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(dark ? Rgb(0x19304a) : Rgb(0xbfd3ea)), null,
                new Rect(0, 0, Width, Height));
            for (var band = 0; band < bands; band++)
            {
                cumulative += circumference[band] / total * tags.Count;
                var count = (int)Math.Round(cumulative) - placement.Count;
                if (count < 1) continue;
                // Narrower latitudes receive fewer tags. Alternate the meridian offset so the centres interleave.
                var cellWidth = Width / (double)count;
                var aspect = 1 / Math.Max(.12, circumference[band]);
                var offset = band % 2 == 0 ? .31 : .81;
                for (var index = 0; index < count; index++)
                {
                    var tag = order[placement.Count];
                    var title = localize(tag.TitleKey);
                    var center = new Point((index + offset) * cellWidth, (band + .5) * rowHeight);
                    var angle = -8 + 16 * random.NextDouble();
                    var color = random.Next(5) == 0 ? accent : foreground;
                    var size = rowHeight * (.265 + .197 * random.NextDouble());
                    var usableWidth = cellWidth * .78 / aspect;
                    var longestWord = title.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .Select(word => new FormattedText(word, CultureInfo.CurrentUICulture,
                            System.Windows.FlowDirection.LeftToRight, Typeface, size, color, 1).Width)
                        .DefaultIfEmpty().Max();
                    if (longestWord > usableWidth - 2) size *= (usableWidth - 2) / longestWord;
                    var text = new FormattedText(title, CultureInfo.CurrentUICulture,
                        System.Windows.FlowDirection.LeftToRight, Typeface, size, color, 1)
                    {
                        MaxTextWidth = usableWidth,
                        TextAlignment = TextAlignment.Center,
                        Trimming = TextTrimming.None
                    };
                    while (text.Height > rowHeight * .74 || text.Width > usableWidth)
                    {
                        size *= .90;
                        text.SetFontSize(size);
                    }

                    var radians = Math.Abs(angle) * Math.PI / 180;
                    var xRadius = (text.Width * Math.Cos(radians) + text.Height * Math.Sin(radians) + 8) * aspect / 2;
                    var yRadius = (text.Height * Math.Cos(radians) + text.Width * Math.Sin(radians) + 6) / 2;
                    var area = new Rect(center.X - xRadius, center.Y - yRadius, xRadius * 2, yRadius * 2);
                    placement.Add(new(tag, title, area, size));
                    DrawLabel(center.X);
                    if (area.Left < 0) DrawLabel(center.X + Width);
                    if (area.Right > Width) DrawLabel(center.X - Width);

                    void DrawLabel(double x)
                    {
                        context.PushTransform(new ScaleTransform(aspect, 1, x, center.Y));
                        context.PushTransform(new RotateTransform(angle, x, center.Y));
                        context.DrawText(text, new Point(x - usableWidth / 2, center.Y - text.Height / 2));
                        context.Pop();
                        context.Pop();
                    }
                }
            }
        }
        Tags = placement;
        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        bitmap.Freeze();
        Image = bitmap;
    }

    private static Color Rgb(uint value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
}
