using System.Windows.Media.Media3D;
using Vector = System.Windows.Vector;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameProjectileMassDistribution(
    double BackgroundMass, Point3D Concentration, double ConcentratedMass, Matrix3D Inertia)
{
    private const double MaximumBackgroundShare = .25;
    private const double MaximumConcentrationOffset = .04;
    private static readonly (Point3D Position, double Volume)[] Background =
        ThrowingGameProjectileGeometry.Hulls.SelectMany(Samples).ToArray();
    private static readonly double Volume = Background.Sum(sample => sample.Volume);
    internal static readonly Point3D BackgroundCenter = (Point3D)(Background.Aggregate(new Vector3D(),
        (sum, sample) => sum + (Vector3D)sample.Position * sample.Volume) / Volume);

    internal static ThrowingGameProjectileMassDistribution Create(double mass, Point3D center)
    {
        var direction = center - BackgroundCenter;
        var distance = direction.Length;
        var backgroundShare = MaximumBackgroundShare;
        var concentration = center;
        if (distance > 1e-8)
        {
            direction /= distance;
            var upper = Math.Min(MaximumConcentrationOffset, distance * MaximumBackgroundShare / (1 - MaximumBackgroundShare));
            var lower = 0d;
            var hulls = ThrowingGameProjectileGeometry.Hulls
                .Where(hull => ThrowingGameProjectileCenterConstraint.Clearance(hull, center) >= -1e-9).ToArray();
            // Correct the small background share so the weighted centroid lands exactly on the marker.
            for (var attempt = 0; attempt < 24; attempt++)
            {
                var middle = (lower + upper) / 2;
                var point = center + direction * middle;
                if (hulls.Any(hull => ThrowingGameProjectileCenterConstraint.Clearance(hull, point) >= 0))
                    lower = middle;
                else
                    upper = middle;
            }
            backgroundShare = lower / (distance + lower);
            concentration += direction * lower;
        }

        var backgroundMass = mass * backgroundShare;
        var concentratedMass = mass - backgroundMass;
        var radius = Math.Clamp(ThrowingGameProjectileGeometry.Hulls.Max(hull =>
            ThrowingGameProjectileCenterConstraint.Clearance(hull, concentration)), 0, .06);
        // Keep the tensor invertible at a mesh corner, where the concentrated volume shrinks to zero.
        var isotropicInertia = .4 * concentratedMass * radius * radius + mass * .0001;
        var inertia = new Matrix3D(isotropicInertia, 0, 0, 0, 0, isotropicInertia, 0, 0,
            0, 0, isotropicInertia, 0, 0, 0, 0, 1);
        AddPointMass(ref inertia, concentration - center, concentratedMass);
        foreach (var (position, sampleVolume) in Background)
            AddPointMass(ref inertia, position - center, backgroundMass * sampleVolume / Volume);
        return new(backgroundMass, concentration, concentratedMass, inertia);
    }

    private static void AddPointMass(ref Matrix3D inertia, Vector3D offset, double mass)
    {
        var (x, y, z) = (offset.X, offset.Y, offset.Z);
        inertia.M11 += mass * (y * y + z * z);
        inertia.M22 += mass * (x * x + z * z);
        inertia.M33 += mass * (x * x + y * y);
        inertia.M12 = inertia.M21 -= mass * x * y;
        inertia.M13 = inertia.M31 -= mass * x * z;
        inertia.M23 = inertia.M32 -= mass * y * z;
    }

    private static IEnumerable<(Point3D Position, double Volume)> Samples(ThrowingGameProjectileHull hull)
    {
        // These quadrature points give the first and second moments of a uniform triangular prism.
        var origin = hull.Outline[0];
        var layer = hull.Thickness / (2 * Math.Sqrt(3));
        for (var index = 1; index < hull.Outline.Length - 1; index++)
        {
            var b = hull.Outline[index] - origin;
            var c = hull.Outline[index + 1] - origin;
            var volume = Math.Abs(Vector.CrossProduct(b, c)) * hull.Thickness / 12;
            var nearOrigin = origin + (b + c) / 6;
            foreach (var point in new[] { nearOrigin, nearOrigin + b / 2, nearOrigin + c / 2 })
            {
                yield return (new(point.X, point.Y, -layer), volume);
                yield return (new(point.X, point.Y, layer), volume);
            }
        }
    }
}
