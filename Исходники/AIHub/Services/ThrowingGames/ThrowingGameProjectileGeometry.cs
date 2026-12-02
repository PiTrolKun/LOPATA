using System.Windows.Media.Media3D;
using Point = System.Windows.Point;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameProjectilePart { Blade, Handle }

internal sealed record ThrowingGameProjectileHull(Point[] Outline, double Thickness, ThrowingGameProjectilePart Part)
{
    internal IEnumerable<Point3D> Vertices()
    {
        foreach (var point in Outline)
        {
            yield return new(point.X, point.Y, -Thickness / 2);
            yield return new(point.X, point.Y, Thickness / 2);
        }
    }

    internal IEnumerable<(Point3D Start, Point3D End)> Edges()
    {
        for (var index = 0; index < Outline.Length; index++)
        {
            var point = Outline[index];
            var next = Outline[(index + 1) % Outline.Length];
            var a = new Point3D(point.X, point.Y, -Thickness / 2);
            var b = new Point3D(point.X, point.Y, Thickness / 2);
            yield return (a, new(next.X, next.Y, -Thickness / 2));
            yield return (b, new(next.X, next.Y, Thickness / 2));
            yield return (a, b);
        }
    }
}

internal static class ThrowingGameProjectileGeometry
{
    // The local origin is the tip. Dimensions are fixed and expressed in metres for the test drop.
    internal static readonly ThrowingGameProjectileHull Shaft = new(
        [new(-.07, .27), new(0, .25), new(.20, .87), new(.13, .89)], .05, ThrowingGameProjectilePart.Handle);
    internal static readonly ThrowingGameProjectileHull Grip = new(
        [new(.08, .86), new(.22, .82), new(.26, .92), new(.12, .96)], .09, ThrowingGameProjectilePart.Handle);
    internal static readonly ThrowingGameProjectileHull Blade = new(
        [new(-.18, .34), new(-.07, .37), new(.10, .28), new(.055, .065), new(0, 0), new(-.12, .10), new(-.20, .24)],
        .06, ThrowingGameProjectilePart.Blade);
    internal static readonly IReadOnlyList<ThrowingGameProjectileHull> Hulls = [Blade, Shaft, Grip];

}
