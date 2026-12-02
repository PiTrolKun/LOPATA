using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameTiltDial : FrameworkElement
{
    internal ThrowingGameTiltDial(bool showHorizon)
    {
        ShowHorizon = showHorizon;
        Width = Height = 196;
        Focusable = true;
        Cursor = Cursors.Cross;
        IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
        IsEnabledChanged += (_, _) => InvalidateVisual();
    }

    internal bool ShowHorizon { get; }
    internal ThrowingGameTilt Tilt { get; private set; }
    internal event Action? TiltChanged;

    internal void SetTilt(ThrowingGameTilt tilt)
    {
        if (Tilt == tilt) return;
        Tilt = tilt;
        InvalidateVisual();
        TiltChanged?.Invoke();
    }

    private Point Center => new(ActualWidth / 2, ActualHeight / 2);
    private double Radius => Math.Max(1, Math.Min(ActualWidth, ActualHeight) / 2 - 12);
    private double TravelRadius => Math.Max(1, Radius - 15);

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        Focus();
        CaptureMouse();
        MoveHandle(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (IsMouseCaptured && e.LeftButton == MouseButtonState.Pressed) MoveHandle(e.GetPosition(this));
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!IsMouseCaptured) return;
        MoveHandle(e.GetPosition(this));
        ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnKeyDown(System.Windows.Input.KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var delta = e.Key switch
        {
            Key.Left => new Point(-1, 0), Key.Right => new Point(1, 0),
            Key.Up => new Point(0, -1), Key.Down => new Point(0, 1),
            _ => new Point()
        };
        if (e.Key == Key.Home) SetTilt(default);
        else if (delta != default)
            SetTilt(ThrowingGameTilt.FromDirection((Tilt.Horizontal + delta.X) / ThrowingGameTilt.Limit,
                (Tilt.Vertical + delta.Y) / ThrowingGameTilt.Limit));
        else return;
        e.Handled = true;
    }

    private void MoveHandle(Point point)
    {
        var delta = point - Center;
        SetTilt(ThrowingGameTilt.FromDirection(delta.X / TravelRadius, delta.Y / TravelRadius));
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        var center = Center;
        var radius = Radius;
        var panel = TryFindResource("PanelBrush") as Brush ?? Brushes.Black;
        var markings = TryFindResource("TextSecondaryBrush") as Brush ?? Brushes.Silver;
        drawing.DrawRectangle(Brushes.Transparent, null, new Rect(RenderSize));
        if (!IsEnabled) drawing.PushOpacity(.5);
        var rim = new Pen(IsKeyboardFocused ? Brushes.DeepSkyBlue : markings, IsKeyboardFocused ? 2.4 : 1.5);
        drawing.DrawEllipse(panel, rim, center, radius, radius);
        var ticks = new Pen(markings, 1.2);
        var manualRadius = TravelRadius * ThrowingGameTilt.ManualLimit / ThrowingGameTilt.Limit;
        var manualBoundary = new Pen(markings, 1) { DashStyle = DashStyles.Dash };
        drawing.DrawEllipse(null, manualBoundary, center, manualRadius, manualRadius);
        foreach (var direction in new[] { new Vector(0, -1), new Vector(1, 0), new Vector(0, 1), new Vector(-1, 0) })
        {
            var start = center + direction * (radius * .42);
            var tip = center + direction * (radius - 16);
            var normal = new Vector(-direction.Y, direction.X);
            var end = tip - direction * 7;
            drawing.DrawLine(ticks, start, tip);
            drawing.DrawLine(ticks, end + normal * 4, tip);
            drawing.DrawLine(ticks, end - normal * 4, tip);
        }

        if (ShowHorizon)
        {
            drawing.PushClip(new EllipseGeometry(center, radius - 1, radius - 1));
            drawing.PushTransform(new RotateTransform(-Tilt.Horizontal, center.X, center.Y));
            var y = center.Y - Tilt.Vertical * radius * 0.7 / ThrowingGameTilt.Limit;
            drawing.DrawLine(new Pen(Brushes.MediumSpringGreen, 2.5),
                new Point(center.X - radius * 2, y), new Point(center.X + radius * 2, y));
            drawing.Pop();
            drawing.Pop();
        }

        drawing.DrawEllipse(null, new Pen(markings, 1), center, 3, 3);
        var handle = center + new Vector(Tilt.Horizontal, Tilt.Vertical) * (TravelRadius / ThrowingGameTilt.Limit);
        drawing.DrawEllipse(Brushes.IndianRed, new Pen(Brushes.White, 1.6), handle, 9, 9);
        if (!IsEnabled) drawing.Pop();
    }
}
