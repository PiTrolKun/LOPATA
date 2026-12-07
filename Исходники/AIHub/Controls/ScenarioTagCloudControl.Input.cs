using System.Diagnostics;
using AIHub.Services;
using Point = System.Windows.Point;

namespace AIHub.Controls;

public sealed partial class ScenarioTagCloudControl
{
    private readonly CloudPointerGesture _gesture = new();
    private Point _previousPointer;
    private long _previousPointerTime;

    private void InitializePointerInput()
    {
        _surface.PreviewMouseLeftButtonDown += (_, e) =>
        {
            if (_surface.CaptureMouse()) BeginPointer(e.GetPosition(_surface));
            e.Handled = true;
        };
        _surface.PreviewMouseMove += (_, e) =>
        {
            e.Handled = _gesture.IsPressed;
            MovePointer(e.GetPosition(_surface));
        };
        _surface.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (!_gesture.IsPressed) return;
            e.Handled = true;
            EndPointer(e.GetPosition(_surface));
        };
        _surface.LostMouseCapture += (_, _) => { _gesture.Cancel(); SyncAnimation(); };
    }

    internal void BeginPointer(Point point)
    {
        _gesture.Begin(point.X, point.Y, HitTag(point));
        _previousPointer = point;
        _previousPointerTime = Stopwatch.GetTimestamp();
        _planetOrbit.ResetThrow();
        UpdatePlanetSound();
        SyncAnimation();
    }

    internal void MovePointer(Point point)
    {
        if (!_gesture.IsPressed)
        {
            UpdatePlanetHover(point);
            return;
        }
        _gesture.Move(point.X, point.Y);
        var now = Stopwatch.GetTimestamp();
        if (_gesture.IsDrag)
        {
            var yawDelta = (point.X - _previousPointer.X) * .006;
            var pitchDelta = (point.Y - _previousPointer.Y) * .004;
            _yaw = Math.IEEERemainder(_yaw + yawDelta, Math.Tau);
            _pitch = Math.IEEERemainder(_pitch + pitchDelta, Math.Tau);
            _planetOrbit.SampleDrag(yawDelta, pitchDelta, Stopwatch.GetElapsedTime(_previousPointerTime, now).TotalSeconds);
            UpdatePlanetSound();
            RefreshPositions();
        }
        _previousPointer = point;
        _previousPointerTime = now;
    }

    internal void EndPointer(Point point)
    {
        var wasDrag = _gesture.IsDrag;
        var clicked = _gesture.End(point.X, point.Y, HitTag(point));
        _planetOrbit.Release(Stopwatch.GetElapsedTime(_previousPointerTime).TotalSeconds, wasDrag);
        UpdatePlanetSound();
        if (_surface.IsMouseCaptured) _surface.ReleaseMouseCapture();
        SyncAnimation();
        if (clicked is null) { UpdatePlanetHover(point); return; }
        RequestDescription(ScenarioNavigationCatalog.GetTag(clicked));
    }

    private string? HitTag(Point point) => _planet.Hit(point)?.Entry.Id;
}
