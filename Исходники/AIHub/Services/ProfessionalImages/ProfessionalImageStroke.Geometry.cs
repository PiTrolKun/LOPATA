using SkiaSharp;
using static AIHub.Services.ProfessionalImages.ProfessionalImageStrokeShape;

namespace AIHub.Services.ProfessionalImages;

internal static partial class ProfessionalImageStroke
{
    internal static bool IsDragShape(ProfessionalImageStrokeShape shape) =>
        shape is not (ProfessionalImageStrokeShape.Brush or Lasso or PolygonLasso or SquareBrush);

    internal static bool IsOutline(ProfessionalImageStrokeShape shape) =>
        shape is Line or HorizontalLine or VerticalLine or DashedLine or RectangleOutline or EllipseOutline;

    internal static SKPath DragPath(ProfessionalImageStrokeShape shape, SKPoint start, SKPoint end)
    {
        var path = new SKPath();
        if (shape is Line or HorizontalLine or VerticalLine or DashedLine)
        {
            if (shape == HorizontalLine) end.Y = start.Y;
            if (shape == VerticalLine) end.X = start.X;
            if (start != end)
            {
                path.MoveTo(start);
                path.LineTo(end);
            }
            return path;
        }

        if (shape is Circle or Square)
        {
            var side = Math.Min(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
            end = new(start.X + MathF.CopySign(side, end.X - start.X), start.Y + MathF.CopySign(side, end.Y - start.Y));
        }
        var box = new SKRect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y),
            Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
        if (box.IsEmpty) return path;
        switch (shape)
        {
            case Ellipse or Circle or EllipseOutline: path.AddOval(box); break;
            case ProfessionalImageStrokeShape.Rectangle or Square or RectangleOutline: path.AddRect(box); break;
            case RoundedRectangle:
                var corner = Math.Min(box.Width, box.Height) * .2f;
                path.AddRoundRect(box, corner, corner);
                break;
            case Triangle:
                AddPolygon(path, [new(box.MidX, box.Top), new(box.Right, box.Bottom), new(box.Left, box.Bottom)]);
                break;
            case Diamond:
                AddPolygon(path, [new(box.MidX, box.Top), new(box.Right, box.MidY),
                    new(box.MidX, box.Bottom), new(box.Left, box.MidY)]);
                break;
            case Hexagon:
                var inset = box.Width * .25f;
                AddPolygon(path, [new(box.Left + inset, box.Top), new(box.Right - inset, box.Top), new(box.Right, box.MidY),
                    new(box.Right - inset, box.Bottom), new(box.Left + inset, box.Bottom), new(box.Left, box.MidY)]);
                break;
        }
        return path;
    }

    internal static SKPath SquareBrushPath(IReadOnlyList<SKPoint> points, float diameter)
    {
        var path = new SKPath();
        var half = diameter / 2;
        for (var index = 0; index < points.Count; index++)
        {
            var point = points[index];
            path.AddRect(new(point.X - half, point.Y - half, point.X + half, point.Y + half));
            if (index == 0 || point == points[index - 1]) continue;
            var start = points[index - 1];
            var dx = point.Y >= start.Y ? -half : half;
            var dy = point.X >= start.X ? half : -half;
            AddPolygon(path, [new(start.X - dx, start.Y - dy), new(point.X - dx, point.Y - dy),
                new(point.X + dx, point.Y + dy), new(start.X + dx, start.Y + dy)]);
        }
        return path;
    }

    private static void AddPolygon(SKPath path, ReadOnlySpan<SKPoint> vertices)
    {
        path.MoveTo(vertices[0]);
        foreach (var vertex in vertices[1..]) path.LineTo(vertex);
        path.Close();
    }
}
