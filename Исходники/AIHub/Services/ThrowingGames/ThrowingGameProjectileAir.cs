using System.Windows.Media.Media3D;
using Vector = System.Windows.Vector;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameProjectileAir
{
    // Sea-level air density and a normally incident flat plate drag coefficient.
    // https://www1.grc.nasa.gov/beginners-guide-to-aeronautics/effects-of-shape-on-drag/
    private const double PressureFactor = .5 * 1.225 * 1.28;
    private static readonly Panel[] Panels = ThrowingGameProjectileGeometry.Hulls.SelectMany(Surface).ToArray();

    internal static void Apply(double seconds, double mass, Point3D center, Matrix3D inverseSpecificInertia,
        ref Vector3D velocity, ref Vector3D momentum, double modelScale = 1)
    {
        var inverseMass = 1 / mass;
        var pressureFactor = seconds * PressureFactor * modelScale * modelScale;
        foreach (var panel in Panels)
        {
            var arm = (panel.Position - center) * modelScale;
            var lever = Vector3D.CrossProduct(arm, panel.Normal);
            var angularVelocity = inverseSpecificInertia.Transform(momentum) * inverseMass;
            var approach = Vector3D.DotProduct(velocity, panel.Normal) + Vector3D.DotProduct(angularVelocity, lever);
            if (approach <= 0) continue;

            var effectiveInverseMass = (1 + Vector3D.DotProduct(lever, inverseSpecificInertia.Transform(lever))) * inverseMass;
            var pressure = pressureFactor * panel.Area * approach;
            // Integrate quadratic drag along the panel normal without reversing its approach speed.
            var impulse = pressure * approach / (1 + pressure * effectiveInverseMass);
            velocity -= panel.Normal * (impulse * inverseMass);
            momentum -= lever * impulse;
        }
    }

    private static IEnumerable<Panel> Surface(ThrowingGameProjectileHull hull)
    {
        var outline = hull.Outline;
        var depth = hull.Thickness / 2;
        var origin = outline[0];
        var isCounterclockwise = Vector.CrossProduct(outline[1] - origin, outline[2] - origin) > 0;
        var outward = isCounterclockwise ? 1 : -1;
        for (var index = 1; index < outline.Length - 1; index++)
        {
            var b = outline[index] - origin;
            var c = outline[index + 1] - origin;
            var center = origin + (b + c) / 3;
            var area = Math.Abs(Vector.CrossProduct(b, c)) / 2;
            yield return new(new(center.X, center.Y, depth), new(0, 0, 1), area);
            yield return new(new(center.X, center.Y, -depth), new(0, 0, -1), area);
        }
        for (var index = 0; index < outline.Length; index++)
        {
            var a = outline[index];
            var edge = outline[(index + 1) % outline.Length] - a;
            var length = edge.Length;
            var center = a + edge / 2;
            yield return new(new(center.X, center.Y, 0), new(outward * edge.Y / length, -outward * edge.X / length, 0),
                length * hull.Thickness);
        }
    }

    private readonly record struct Panel(Point3D Position, Vector3D Normal, double Area);
}
