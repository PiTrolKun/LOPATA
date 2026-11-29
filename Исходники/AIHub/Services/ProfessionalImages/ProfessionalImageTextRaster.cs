using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageTextSpec(string Text, string Font, double Size, string? Style = null);

internal sealed record ProfessionalImageTextPixels(LayerSource Raster, ProfessionalImageRegion Bounds);

internal static class ProfessionalImageTextRaster
{
    internal const int MaxCharacters = 96;
    internal const int MaxStyle = 400;

    internal static ProfessionalImageTextPixels Render(ProfessionalImageTextSpec spec, Rect placement, Size canvas,
        Color color, Point? anchor = null, IReadOnlyList<Point>? path = null, bool smooth = false)
    {
        if (string.IsNullOrWhiteSpace(spec.Text) || spec.Text.Length > MaxCharacters || spec.Text.Any(char.IsControl) ||
            !double.IsFinite(spec.Size) || spec.Size is < 8 or > 512 || color.A == 0)
            throw new InvalidDataException("ProfessionalImage.TextInvalid");
        var typeface = new Typeface(new FontFamily(spec.Font), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        var brush = new SolidColorBrush(color);
        Geometry geometry;
        if (path is not null)
            geometry = AlongPath(spec.Text, typeface, spec.Size, path, smooth);
        else
        {
            var formatted = Format(spec.Text, typeface, spec.Size);
            if (anchor is null)
            {
                var width = Math.Max(1, formatted.WidthIncludingTrailingWhitespace);
                var scale = Math.Min(1, Math.Min(placement.Width / width, placement.Height / Math.Max(1, formatted.Height)));
                formatted = Format(spec.Text, typeface, Math.Max(1, spec.Size * scale));
            }
            var origin = anchor ?? new Point(placement.X + (placement.Width - formatted.Width) / 2,
                placement.Y + (placement.Height - formatted.Height) / 2);
            geometry = formatted.BuildGeometry(origin);
        }

        var clipped = Rect.Intersect(geometry.Bounds, new Rect(canvas));
        if (clipped.IsEmpty || clipped.Width < 1 || clipped.Height < 1)
            throw new InvalidDataException("ProfessionalImage.TextOutside");
        var x = (int)Math.Floor(clipped.Left);
        var y = (int)Math.Floor(clipped.Top);
        var widthPx = (int)Math.Ceiling(clipped.Right) - x;
        var heightPx = (int)Math.Ceiling(clipped.Bottom) - y;
        if ((long)widthPx * heightPx > LayerSource.MaxPixels)
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");

        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            drawing.PushTransform(new TranslateTransform(-x, -y));
            drawing.DrawGeometry(brush, null, geometry);
            drawing.Pop();
        }
        var rendered = new RenderTargetBitmap(widthPx, heightPx, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(visual);
        var pixels = new byte[checked(widthPx * heightPx * 4)];
        new FormatConvertedBitmap(rendered, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, widthPx * 4, 0);
        return new(new(spec.Text, [], widthPx, heightPx, pixels), new(x, y, widthPx, heightPx));
    }

    private static FormattedText Format(string text, Typeface face, double size) =>
        new(text, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight, face, size, Brushes.White, 1);

    private static Geometry AlongPath(string text, Typeface face, double size, IReadOnlyList<Point> input, bool smooth)
    {
        if (input.Count is < 2 or > 4096) throw new InvalidDataException("ProfessionalImage.TextPathShort");
        var points = input.Where((point, i) => i == 0 || (point - input[i - 1]).Length > .5).ToArray();
        if (smooth && points.Length > 3)
            points = points.Select((point, i) => i == 0 || i == points.Length - 1 ? point :
                new Point((points[i - 1].X + 2 * point.X + points[i + 1].X) / 4,
                    (points[i - 1].Y + 2 * point.Y + points[i + 1].Y) / 4)).ToArray();
        var length = new double[points.Length];
        for (var i = 1; i < points.Length; i++) length[i] = length[i - 1] + (points[i] - points[i - 1]).Length;
        if (length[^1] < 12) throw new InvalidDataException("ProfessionalImage.TextPathShort");
        var elements = StringInfo.GetTextElementEnumerator(text);
        var letters = new List<string>();
        while (elements.MoveNext()) letters.Add(elements.GetTextElement());
        var metrics = letters.Select(letter => Format(letter, face, size)).ToArray();
        var total = metrics.Sum(letter => letter.WidthIncludingTrailingWhitespace);
        var available = length[^1] * .96;
        size = Math.Min(size, size * available / Math.Max(1, total));
        for (var attempt = 0; attempt < 6 && size >= 4; attempt++, size *= .84)
        {
            metrics = letters.Select(letter => Format(letter, face, size)).ToArray();
            var advance = metrics.Sum(letter => letter.WidthIncludingTrailingWhitespace);
            double distance = (length[^1] - advance) / 2;
            var group = new GeometryGroup { FillRule = FillRule.Nonzero };
            var placed = new List<Geometry>();
            var fits = true;
            for (var i = 0; i < letters.Count && fits; i++)
            {
                var letter = metrics[i];
                var step = letter.WidthIncludingTrailingWhitespace;
                if (!string.IsNullOrWhiteSpace(letters[i]))
                {
                    var shape = letter.BuildGeometry(new Point(-step / 2, -letter.Baseline));
                    while (true)
                    {
                        var center = distance + step / 2;
                        if (center > length[^1]) { fits = false; break; }
                        var point = At(center);
                        var vector = At(center + size * .18) - At(center - size * .18);
                        shape.Transform = new TransformGroup
                        {
                            Children = [new RotateTransform(Math.Atan2(vector.Y, vector.X) * 180 / Math.PI),
                                new TranslateTransform(point.X, point.Y)]
                        };
                        if (!placed.Any(other => other.Bounds.IntersectsWith(shape.Bounds) &&
                            other.FillContainsWithDetail(shape) != IntersectionDetail.Empty))
                        {
                            placed.Add(shape);
                            group.Children.Add(shape);
                            break;
                        }
                        distance += Math.Max(1, size * .035);
                    }
                }
                distance += step;
            }
            if (fits) return group;
        }
        throw new InvalidDataException("ProfessionalImage.TextPathShort");

        Point At(double d)
        {
            d = Math.Clamp(d, 0, length[^1]);
            var index = Array.BinarySearch(length, d);
            if (index >= 0) return points[index];
            var end = ~index;
            return points[end - 1] + (points[end] - points[end - 1]) *
                ((d - length[end - 1]) / (length[end] - length[end - 1]));
        }
    }
}
