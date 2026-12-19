using AIHub.Services;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;

namespace AIHub.Controls;

public sealed partial class SoundWave
{
    const double FadeTop = 31;
    double FadeBottom => Math.Max(FadeTop + 1, ActualHeight - 10);
    SoundBus? _fadeBus;
    DrawingGroup? _fadeOverlay;
    FadePoint[]? _draft;
    int _moving;
    Point _grab;
    FadePoint _origin = new(0, 100);

    internal Action<SoundBus, FadePoint[]>? FadeChanged;
    internal SoundBus? FadeBus
    {
        get => _fadeBus;
        set
        {
            if (_fadeBus == value) return;
            CancelFade();
            _seekTimer.Stop();
            _fadeBus = value;
            ToolTip = value != null ? Translate("FadeHelp") : Translate("WaveHelp");
            Redraw();
        }
    }

    double FadeY(double percent) => FadeBottom - (FadeBottom - FadeTop) * percent / 100;
    double FadePercent(double y) => Math.Round(Math.Clamp((FadeBottom - y) * 100 / (FadeBottom - FadeTop), 0, 100), 3);

    int HitPoint(FadePoint[] points, Point mouse)
    {
        int hit = -1;
        double closest = 100;
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            if (p.Frame < _left || p.Frame > _right || p.Frame >= Last) continue;
            double dx = X(p.Frame) - mouse.X, dy = FadeY(p.Percent) - mouse.Y;
            double distance = dx * dx + dy * dy;
            if (distance <= closest) { hit = i; closest = distance; }
        }
        return hit;
    }

    // Work on a private copy through the whole gesture. Rendering and undo
    // only receive one finished edit, never a stream of intermediate positions.
    void BeginFade(Point mouse)
    {
        if (FadeBus is not { } bus || Last <= First) return;
        ToolTip = null;
        _grab = mouse;
        var points = _plan.Levels.Curve(bus);
        _moving = HitPoint(points, mouse);
        if (_moving < 0)
        {
            int frame = Math.Clamp(Frame(mouse.X), First, Last - 1);
            if (_left == First && mouse.X <= 4) frame = First;
            if (_right == Last && mouse.X >= ActualWidth - 4) frame = Last - 1;
            // A lone point would set a constant level for the whole song.
            // Start the first envelope at unity at the two real audio endpoints.
            if (points.Length == 0 && Last - First > 1)
                points = [new(First, 100), new(Last - 1, 100)];
            _moving = Array.FindIndex(points, p => p.Frame >= frame);
            if (_moving < 0) _moving = points.Length;
            var added = new FadePoint(frame, FadePercent(mouse.Y));
            if (_moving < points.Length && points[_moving].Frame == frame) points[_moving] = added;
            else points = [..points[.._moving], added, ..points[_moving..]];
        }
        _draft = points;
        _origin = points[_moving];
        _fadeOverlay = null;
        InvalidateVisual();
    }

    void MoveFade(Point mouse)
    {
        if (_draft == null) return;
        // Move relative to the grab position. A vertical drag must keep the
        // exact sample, including when many frames fit under one pixel.
        // A change in backing-track offset can leave older points outside
        // the current song. Preserve them and keep the active point in range.
        int from = _moving == 0 ? First : Math.Max(First, _draft[_moving - 1].Frame + 1);
        int to = _moving == _draft.Length - 1 ? Last - 1 : Math.Min(Last - 1, _draft[_moving + 1].Frame - 1);
        if (to < from) return;
        int frame = _origin.Frame + Frame(mouse.X) - Frame(_grab.X);
        if (mouse.X != _grab.X && mouse.X <= 0) frame = _left;
        if (mouse.X != _grab.X && mouse.X >= ActualWidth) frame = _right;
        double value = mouse.Y == _grab.Y ? _origin.Percent :
            mouse.Y <= FadeTop ? 100 : mouse.Y >= FadeBottom ? 0 :
            FadePercent(FadeY(_origin.Percent) + mouse.Y - _grab.Y);
        var point = new FadePoint(Math.Clamp(frame, from, to), value);
        if (_draft[_moving] == point) return;
        _draft[_moving] = point;
        _fadeOverlay = null;
        InvalidateVisual();
    }

    void EndFade(Point mouse)
    {
        MoveFade(mouse);
        var result = _draft;
        CancelFade();
        if (FadeBus is { } bus && result != null && !result.SequenceEqual(_plan.Levels.Curve(bus)))
            FadeChanged?.Invoke(bus, result);
    }

    void CancelFade()
    {
        if (_draft == null) return;
        _draft = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        _fadeOverlay = null;
        InvalidateVisual();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        CancelFade();
        base.OnLostMouseCapture(e);
    }

    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        if (FadeBus is not { } bus || _take == null) { base.OnMouseRightButtonDown(e); return; }
        e.Handled = true;
        if (_draft != null) { CancelFade(); return; }
        RemoveFadePoint(bus, e.GetPosition(this));
    }

    void RemoveFadePoint(SoundBus bus, Point mouse)
    {
        var points = _plan.Levels.Curve(bus);
        int hit = HitPoint(points, mouse);
        if (hit >= 0) FadeChanged?.Invoke(bus, [..points[..hit], ..points[(hit + 1)..]]);
    }

    // Cache separately from the peaks so a drag never rescans a recording.
    DrawingGroup DrawFade(SoundBus bus)
    {
        var result = new DrawingGroup();
        using var dc = result.Open();
        var color = bus switch
        {
            SoundBus.Music => Brushes.Plum,
            SoundBus.Voice => Brushes.Aqua,
            _ => Brushes.Gold
        };
        var points = _draft ?? _plan.Levels.Curve(bus);
        var grid = new Pen(Brushes.LightSteelBlue, 1) { DashStyle = DashStyles.Dash };
        dc.PushOpacity(.35);
        foreach (var y in new[] { FadeTop, FadeY(50), FadeBottom })
            dc.DrawLine(grid, new Point(0, y), new Point(ActualWidth, y));
        dc.Pop();

        Point Center(FadePoint p) => new(X(p.Frame), FadeY(p.Percent));
        var curve = new StreamGeometry();
        using (var context = curve.Open())
        {
            context.BeginFigure(new Point(X(First), FadeY(points.FirstOrDefault()?.Percent ?? 100)), false, false);
            foreach (var p in points) context.LineTo(Center(p), true, false);
            context.LineTo(new Point(X(Last), FadeY(points.LastOrDefault()?.Percent ?? 100)), true, false);
        }
        dc.DrawGeometry(null, new Pen(Brushes.Black, 4), curve);
        dc.DrawGeometry(null, new Pen(color, 2), curve);

        var outline = new Pen(Brushes.Black, 1.5);
        double previous = -60;
        if (points.Length == 0) Label(dc, "100 %", 8, FadeTop + 4, color);
        for (int i = 0; i < points.Length; i++)
        {
            var p = points[i];
            var center = Center(p);
            if (center.X < 0 || center.X > ActualWidth || p.Frame >= Last) continue;
            bool active = _draft != null && i == _moving;
            dc.DrawEllipse(active ? Brushes.White : color, outline, center, active ? 7 : 5, active ? 7 : 5);
            if (active || center.X - previous < 62) continue;
            previous = center.X;
            Badge(p, false);
        }
        if (_draft != null) Badge(_draft[_moving], true);
        return result;

        void Badge(FadePoint p, bool active)
        {
            var center = Center(p);
            double width = active ? 144 : 62;
            double x = Math.Clamp(center.X - width / 2, 0, Math.Max(0, ActualWidth - width));
            double y = center.Y < FadeTop + 28 ? center.Y + 9 : center.Y - 27;
            dc.DrawRoundedRectangle(Brushes.Black, null, new Rect(x, y, width, 18), 4, 4);
            string value = p.Percent.ToString("0.###") + " %";
            Label(dc, active ? Time(p.Frame) + " · " + value : value, x + 5, y, active ? Brushes.White : color);
        }
    }
}
