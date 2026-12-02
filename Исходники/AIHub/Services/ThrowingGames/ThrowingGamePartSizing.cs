using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGamePartSizing
{
    private static readonly Point3D[] WedgeCorners =
    [
        new(-.5, -.5, -.5), new(.5, -.5, -.5), new(.5, .5, -.5),
        new(-.5, -.5, .5), new(.5, -.5, .5), new(.5, .5, .5)
    ];

    internal static Matrix3D Transform(ThrowingGamePartPrimitive primitive)
    {
        var transform = Matrix3D.Identity;
        transform.Scale(new(primitive.SizeX, primitive.SizeY, primitive.SizeZ));
        transform.Rotate(new Quaternion(new(1, 0, 0), primitive.RotateX));
        transform.Rotate(new Quaternion(new(0, 1, 0), primitive.RotateY));
        transform.Rotate(new Quaternion(new(0, 0, 1), primitive.RotateZ));
        transform.Translate(new(primitive.X, primitive.Y, primitive.Z));
        return transform;
    }

    internal static bool Fits(ThrowingGamePart part, double maximum) =>
        double.IsFinite(maximum) && maximum > 0 && MaxSpan(part) <= maximum * (1 + 1e-10);

    internal static ThrowingGamePart? Fit(ThrowingGamePart part, double maximum)
    {
        var span = MaxSpan(part);
        if (!(maximum > 0 && double.IsFinite(maximum) && span > maximum)) return Fits(part, maximum) ? part : null;
        var ratio = maximum / span;
        var scaled = part with
        {
            Primitives = [.. part.Primitives.Select(primitive => primitive with
            {
                SizeX = primitive.SizeX * ratio, SizeY = primitive.SizeY * ratio, SizeZ = primitive.SizeZ * ratio,
                X = primitive.X * ratio, Y = primitive.Y * ratio, Z = primitive.Z * ratio
            })]
        };
        return scaled.IsValid && Fits(scaled, maximum) ? scaled : null;
    }

    private static double MaxSpan(ThrowingGamePart part)
    {
        var bounds = Rect3D.Empty;
        foreach (var primitive in part.Primitives)
        {
            var transform = Transform(primitive);
            if (primitive.Shape == ThrowingGamePartShape.Wedge)
            {
                foreach (var corner in WedgeCorners) bounds.Union(transform.Transform(corner));
                continue;
            }

            var halfX = transform.Transform(new Vector3D(.5, 0, 0));
            var halfY = transform.Transform(new Vector3D(0, .5, 0));
            var halfZ = transform.Transform(new Vector3D(0, 0, .5));
            var center = new Point3D(primitive.X, primitive.Y, primitive.Z);
            var extent = new Vector3D(
                Extent(primitive.Shape, halfX.X, halfY.X, halfZ.X),
                Extent(primitive.Shape, halfX.Y, halfY.Y, halfZ.Y),
                Extent(primitive.Shape, halfX.Z, halfY.Z, halfZ.Z));
            bounds.Union(center - extent);
            bounds.Union(center + extent);
        }
        return Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ));
    }

    private static double Extent(ThrowingGamePartShape shape, double x, double y, double z) => shape switch
    {
        ThrowingGamePartShape.Sphere => Math.Sqrt(x * x + y * y + z * z),
        ThrowingGamePartShape.Cylinder => Math.Abs(y) + double.Hypot(x, z),
        _ => Math.Abs(x) + Math.Abs(y) + Math.Abs(z)
    };
}
