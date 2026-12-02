using System.Windows.Media.Media3D;
using Point = System.Windows.Point;
using Vector = System.Windows.Vector;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameProjectileCenterConstraint
{
    internal static ThrowingGameProjectilePoint Clamp(Point3D requested)
    {
        var target = new Point(requested.X, requested.Y);
        var best = default(Point3D);
        var distance = double.PositiveInfinity;
        foreach (var hull in ThrowingGameProjectileGeometry.Hulls)
        {
            var nearest = Nearest(hull.Outline, target);
            var point = new Point3D(nearest.X, nearest.Y, Math.Clamp(requested.Z, -hull.Thickness / 2, hull.Thickness / 2));
            var squared = (point - requested).LengthSquared;
            if (squared >= distance) continue;
            best = point;
            distance = squared;
        }
        return new(best.X, best.Y, best.Z);
    }

    internal static bool Contains(ThrowingGameProjectilePoint point)
    {
        var local = point.ToPoint();
        return (Clamp(local).ToPoint() - local).LengthSquared <= 1e-10;
    }

    internal static double Clearance(ThrowingGameProjectileHull hull, Point3D point)
    {
        var target = new Point(point.X, point.Y);
        var planar = Nearest(hull.Outline, target, out var edgeDistance);
        return Math.Min(hull.Thickness / 2 - Math.Abs(point.Z), planar == target ? edgeDistance : -edgeDistance);
    }

    internal static ThrowingGameProjectilePoint AdjustDepth(Point3D point, double delta)
    {
        var position = new Point(point.X, point.Y);
        var half = ThrowingGameProjectileGeometry.Hulls
            .Where(hull => (Nearest(hull.Outline, position) - position).LengthSquared <= 1e-14)
            .Select(hull => hull.Thickness / 2).DefaultIfEmpty().Max();
        return new(point.X, point.Y, Math.Clamp(point.Z + delta, -half, half));
    }

    private static Point Nearest(IReadOnlyList<Point> outline, Point point) => Nearest(outline, point, out _);

    private static Point Nearest(IReadOnlyList<Point> outline, Point point, out double edgeDistance)
    {
        var left = false;
        var right = false;
        var best = default(Point);
        var distance = double.PositiveInfinity;
        for (var index = 0; index < outline.Count; index++)
        {
            var a = outline[index];
            var direction = outline[(index + 1) % outline.Count] - a;
            var relative = point - a;
            var side = Vector.CrossProduct(direction, relative);
            left |= side > 1e-10;
            right |= side < -1e-10;
            var closest = a + Math.Clamp(Vector.Multiply(relative, direction) / direction.LengthSquared, 0, 1) * direction;
            var squared = (closest - point).LengthSquared;
            if (squared >= distance) continue;
            best = closest;
            distance = squared;
        }
        edgeDistance = Math.Sqrt(distance);
        return left && right ? best : point;
    }
}
