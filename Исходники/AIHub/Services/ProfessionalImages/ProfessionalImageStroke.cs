using AIHub.Services.ImageLayers;
using SkiaSharp;

namespace AIHub.Services.ProfessionalImages;

internal enum ProfessionalImageStrokeShape
{
    Ellipse, Lasso, Brush, Circle, Rectangle, Square, RoundedRectangle, Triangle, Diamond, Hexagon,
    PolygonLasso, SquareBrush, Line, HorizontalLine, VerticalLine, DashedLine, RectangleOutline, EllipseOutline
}
internal enum ProfessionalImageSelectionMode { Replace, Add, Subtract, Intersect }

internal static partial class ProfessionalImageStroke
{
    internal static LayerMask Mask(int width, int height, IReadOnlyList<SKPoint> points,
        ProfessionalImageStrokeShape shape, float diameter)
    {
        if (points.Count == 0 || !ProfessionalImageCanvas.SupportedSize(width, height))
            throw new ArgumentException("ProfessionalImages.InvalidRegion");
        using var pixels = new SKBitmap(width, height, SKColorType.Alpha8, SKAlphaType.Premul);
        using var canvas = new SKCanvas(pixels);
        using var paint = new SKPaint { Color = SKColors.White, IsAntialias = false };
        canvas.Clear(SKColors.Transparent);
        var first = points[0];
        var last = points[^1];
        if (IsDragShape(shape))
        {
            using var path = DragPath(shape, first, last);
            using var dash = shape == ProfessionalImageStrokeShape.DashedLine
                ? SKPathEffect.CreateDash([diameter * 3, diameter * 2], 0) : null;
            if (IsOutline(shape))
            {
                ConfigurePen(paint, diameter);
                paint.PathEffect = dash;
            }
            canvas.DrawPath(path, paint);
        }
        else if (shape == ProfessionalImageStrokeShape.SquareBrush)
        {
            using var path = SquareBrushPath(points, diameter);
            canvas.DrawPath(path, paint);
        }
        else if (shape == ProfessionalImageStrokeShape.Brush && points.Count == 1)
            canvas.DrawCircle(first, diameter / 2, paint);
        else
        {
            using var path = new SKPath();
            path.MoveTo(first);
            for (int i = 1; i < points.Count; i++) path.LineTo(points[i]);
            if (shape is ProfessionalImageStrokeShape.Lasso or ProfessionalImageStrokeShape.PolygonLasso) path.Close();
            else ConfigurePen(paint, diameter);
            canvas.DrawPath(path, paint);
        }
        canvas.Flush();
        var data = pixels.Bytes;
        var stride = pixels.RowBytes;
        return LayerMask.Build(width * height, bits =>
        {
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++) bits[y * width + x] = data[y * stride + x] > 0;
        });
    }

    private static void ConfigurePen(SKPaint paint, float diameter)
    {
        paint.Style = SKPaintStyle.Stroke;
        paint.StrokeCap = SKStrokeCap.Round;
        paint.StrokeJoin = SKStrokeJoin.Round;
        paint.StrokeWidth = diameter;
    }

    internal static LayerMask Combine(LayerMask stroke, LayerMask? previous, ProfessionalImageSelectionMode mode) =>
        (previous, mode) switch
        {
            ({ } prior, ProfessionalImageSelectionMode.Add) => prior.Union(stroke),
            ({ } prior, ProfessionalImageSelectionMode.Subtract) => prior.Difference(stroke),
            ({ } prior, ProfessionalImageSelectionMode.Intersect) => prior.Intersect(stroke),
            (null, ProfessionalImageSelectionMode.Subtract or ProfessionalImageSelectionMode.Intersect) => new(stroke.Length),
            _ => stroke
        };
}
