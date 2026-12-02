using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameAimOverlay : FrameworkElement
{
    private static readonly Pen Outline = Stroke(Brushes.Black, 10);
    private static readonly Pen Edge = Stroke(Brushes.Black, 4);
    private static readonly Pen Accent = Stroke(Brushes.Gold, 5);
    private static readonly Pen Track = Stroke(Brushes.White, 2);
    private readonly Viewport3D _viewport;
    private Point3D _anchor;
    private Vector3D _axis;
    private ThrowingGameAimStep _step;
    private double _position;

    internal ThrowingGameAimOverlay(Viewport3D viewport)
    {
        _viewport = viewport;
        IsHitTestVisible = false;
        Visibility = Visibility.Collapsed;
    }

    internal void Show(Point3D anchor, Vector3D axis, ThrowingGameAimStep step, double position)
    {
        (_anchor, _axis, _step, _position) = (anchor, axis, step, position);
        Visibility = Visibility.Visible;
        InvalidateVisual();
    }

    internal void Hide() => Visibility = Visibility.Collapsed;

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_viewport.Camera is not OrthographicCamera camera || ActualWidth < 1 || ActualHeight < 1) return;
        var forward = camera.LookDirection;
        forward.Normalize();
        var right = Vector3D.CrossProduct(forward, camera.UpDirection);
        right.Normalize();
        var up = Vector3D.CrossProduct(right, forward);
        var offset = _anchor - camera.Position;
        var scale = ActualWidth / camera.Width;
        var start = new Point(ActualWidth * .5 + Vector3D.DotProduct(offset, right) * scale,
            ActualHeight * .5 - Vector3D.DotProduct(offset, up) * scale);
        var direction = new Vector(Vector3D.DotProduct(_axis, right), -Vector3D.DotProduct(_axis, up));
        if (direction.LengthSquared < 1e-8) direction = new(0, -1);
        direction.Normalize();

        var length = Math.Min(156, Math.Min(ActualWidth, ActualHeight) * .44);
        var span = direction * length;
        start.X = Fit(start.X, span.X, ActualWidth);
        start.Y = Fit(start.Y, span.Y, ActualHeight);
        var tip = start + span;
        var normal = new Vector(-direction.Y, direction.X);
        dc.DrawEllipse(Brushes.Gold, Edge, start, 7, 7);
        dc.DrawLine(Outline, start, tip);
        if (_step == ThrowingGameAimStep.Effort)
        {
            dc.DrawLine(Track, start, tip);
            var value = start + span * _position;
            dc.DrawLine(Accent, start, value);
            dc.DrawLine(Outline, value - normal * 12, value + normal * 12);
            dc.DrawLine(Accent, value - normal * 12, value + normal * 12);
        }
        else
        {
            dc.DrawLine(Accent, start, tip);
            var head = new StreamGeometry();
            using (var path = head.Open())
            {
                path.BeginFigure(tip, isFilled: true, isClosed: true);
                path.LineTo(tip - direction * 24 + normal * 13, isStroked: true, isSmoothJoin: true);
                path.LineTo(tip - direction * 24 - normal * 13, isStroked: true, isSmoothJoin: true);
            }
            dc.DrawGeometry(Brushes.Gold, Edge, head);
        }
    }

    private static double Fit(double origin, double extent, double size)
    {
        const double padding = 22;
        var minimum = padding - Math.Min(0, extent);
        var maximum = size - padding - Math.Max(0, extent);
        return minimum < maximum ? Math.Clamp(origin, minimum, maximum) : (size - extent) * .5;
    }

    private static Pen Stroke(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
}
