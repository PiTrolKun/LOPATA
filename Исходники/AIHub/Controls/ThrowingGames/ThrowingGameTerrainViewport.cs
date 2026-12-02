using System.Windows;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameTerrainViewport
{
    private const double MaximumZoom = 12;
    private double _zoom = 1;
    private Vector _pan;

    internal Rect Bounds(Size viewport, Size image)
    {
        if (viewport.Width <= 0 || viewport.Height <= 0 || image.Width <= 0 || image.Height <= 0)
            return Rect.Empty;

        var factor = _zoom * Math.Min(viewport.Width / image.Width, viewport.Height / image.Height);
        var width = image.Width * factor;
        var height = image.Height * factor;
        var centerX = (viewport.Width - width) / 2;
        var centerY = (viewport.Height - height) / 2;
        var pan = ClampPan(_pan, centerX, centerY);
        return new(centerX + pan.X, centerY + pan.Y, width, height);
    }

    internal bool ZoomAt(Size viewport, Size image, Point pointer, int wheelDelta)
    {
        var previous = Bounds(viewport, image);
        var next = Math.Clamp(_zoom * Math.Pow(1.2, wheelDelta / 120d), 1, MaximumZoom);
        if (previous.IsEmpty || !previous.Contains(pointer) || Math.Abs(next - _zoom) < 1e-8) return false;

        var ratio = next / _zoom;
        var left = pointer.X - (pointer.X - previous.X) * ratio;
        var top = pointer.Y - (pointer.Y - previous.Y) * ratio;
        var centerX = (viewport.Width - previous.Width * ratio) / 2;
        var centerY = (viewport.Height - previous.Height * ratio) / 2;
        _zoom = next;
        _pan = ClampPan(new(left - centerX, top - centerY), centerX, centerY);
        return true;
    }

    internal void MoveBy(Size viewport, Size image, Vector delta)
    {
        var bounds = Bounds(viewport, image);
        if (bounds.IsEmpty) return;
        var centerX = (viewport.Width - bounds.Width) / 2;
        var centerY = (viewport.Height - bounds.Height) / 2;
        _pan = ClampPan(new(bounds.X - centerX + delta.X, bounds.Y - centerY + delta.Y), centerX, centerY);
    }

    private static Vector ClampPan(Vector pan, double centerX, double centerY)
    {
        var limitX = Math.Max(0, -centerX);
        var limitY = Math.Max(0, -centerY);
        return new(Math.Clamp(pan.X, -limitX, limitX), Math.Clamp(pan.Y, -limitY, limitY));
    }
}
