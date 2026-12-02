using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationViewport
{
    private static readonly System.Windows.Media.Pen FlightLine = FrozenPen(Color.FromRgb(165, 232, 255), 2);
    private static readonly System.Windows.Media.Pen ImpactMarker = FrozenPen(Color.FromRgb(255, 149, 98), 2);
    private static readonly System.Windows.Media.Pen TargetMarker = FrozenPen(Color.FromRgb(163, 232, 167), 1.5);

    private void DrawDirectedShot(DrawingContext drawing, Rect bounds, ThrowingGameCalibrationTrialSurface surface,
        ThrowingGameDirectedShotPreview preview, double pixelsPerUnit, bool spatialSide)
    {
        var markers = preview.Markers;
        var referenceY = markers.Floor.Y;
        Point Project(Point3D position) => ProjectDirected(bounds, surface, position, referenceY, pixelsPerUnit);
        var start = OnImage(bounds, markers.Start.X, markers.Start.Y);
        var target = OnImage(bounds, markers.Target.X, markers.Target.Y);
        DrawMarker(start, markers.Floor.Z, PinLine, 5);
        DrawMarker(target, markers.Goal.Z, TargetMarker, 5);
        if (preview.Aim is { } adjustedAim)
        {
            // Anchor the aim offsets to the image target, independently of its height.
            var aim = target + (Project(adjustedAim) - Project(markers.Goal));
            if ((aim - target).LengthSquared > 36)
            {
                var horizontal = new Vector(5, 0);
                var vertical = new Vector(0, 5);
                var masked = MaskAt(adjustedAim.Z);
                drawing.DrawLine(PinOutline, aim - horizontal, aim + horizontal);
                drawing.DrawLine(PinOutline, aim - vertical, aim + vertical);
                drawing.DrawLine(TargetMarker, aim - horizontal, aim + horizontal);
                drawing.DrawLine(TargetMarker, aim - vertical, aim + vertical);
                if (masked) drawing.Pop();
            }
        }
        if (preview.TargetCenter is { } targetCenter)
        {
            var arrival = Project(targetCenter);
            if ((arrival - target).LengthSquared > 144) DrawMarker(arrival, targetCenter.Z, TargetMarker, 8);
        }

        if (preview.Forecast is not { Points.Count: > 0 } forecast) return;
        var launch = forecast.Points[0];
        if (spatialSide && _sideTrialVisibility is not null)
        {
            var masked = PushForegroundVisibility(drawing, bounds);
            DrawFlightCurve(forecast.Points, Project, surface.SideForegroundZ, behind: true);
            if (masked) drawing.Pop();
            DrawFlightCurve(forecast.Points, Project, surface.SideForegroundZ, behind: false);
        }
        else DrawFlightCurve(forecast.Points, Project);
        var launchMask = MaskAt(launch.Z);
        drawing.DrawEllipse(LaunchFill, PinOutline, Project(launch), 4, 4);
        if (launchMask) drawing.Pop();
        if (forecast.FirstContact is { } contact)
            DrawMarker(Project(contact), contact.Z, ImpactMarker, 6);

        bool MaskAt(double z) => spatialSide && z <= surface.SideForegroundZ
            && PushForegroundVisibility(drawing, bounds);

        void DrawMarker(Point point, double z, System.Windows.Media.Pen pen, double radius)
        {
            var masked = MaskAt(z);
            drawing.DrawEllipse(null, PinOutline, point, radius, radius);
            drawing.DrawEllipse(null, pen, point, radius, radius);
            if (masked) drawing.Pop();
        }

        void DrawFlightCurve(IReadOnlyList<Point3D> points, Func<Point3D, Point> project, double? foreground = null,
            bool behind = false)
        {
            var curve = new StreamGeometry();
            using (var path = curve.Open())
            {
                Point3D? previousEnd = null;
                for (var index = 1; index < points.Count; index++)
                {
                    var from = points[index - 1];
                    var to = points[index];
                    if (foreground is double plane)
                    {
                        var fromVisible = (from.Z <= plane) == behind;
                        var toVisible = (to.Z <= plane) == behind;
                        if (!fromVisible && !toVisible) continue;
                        if (fromVisible != toVisible)
                        {
                            var crossing = from + (plane - from.Z) / (to.Z - from.Z) * (to - from);
                            if (fromVisible) to = crossing;
                            else from = crossing;
                        }
                    }

                    if (from != previousEnd) path.BeginFigure(project(from), false, false);
                    path.LineTo(project(to), true, false);
                    previousEnd = to;
                }
            }
            drawing.DrawGeometry(null, PinOutline, curve);
            drawing.DrawGeometry(null, FlightLine, curve);
        }
    }

    private Point ProjectDirected(Rect bounds, ThrowingGameCalibrationTrialSurface surface, Point3D position,
        double referenceY, double pixelsPerUnit)
    {
        var u = position.X / surface.SpanX + .5;
        if (surface.IsSide) return OnImage(bounds, u, .5 - position.Y / surface.SpanV);
        var v = position.Z / surface.SpanV + .5;
        var offset = _sceneCamera.Transform(new Vector3D(0, (position.Y - referenceY) * pixelsPerUnit, 0));
        return OnImage(bounds, u, v) + new Vector(offset.X, -offset.Y);
    }
}
