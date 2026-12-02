using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameRoundTarget
{
    private const double GroundClearance = .002;
    private static readonly Vector3D Up = new(0, 1, 0);
    private readonly Vector3D _right;
    private readonly Matrix3D _toWorld;
    private readonly Matrix3D _toLocal;
    private readonly Rect3D _bounds;

    internal ThrowingGameRoundTarget(Point3D center, Vector3D normal, double diameter, double centerSoftness)
    {
        normal.Y = 0;
        if (normal.LengthSquared < 1e-12 || !double.IsFinite(normal.LengthSquared))
            throw new ArgumentOutOfRangeException(nameof(normal));
        if (diameter <= 0 || !double.IsFinite(diameter)) throw new ArgumentOutOfRangeException(nameof(diameter));
        if (!(centerSoftness is >= 0 and <= 100)) throw new ArgumentOutOfRangeException(nameof(centerSoftness));
        normal.Normalize();
        Center = center;
        Normal = normal;
        Diameter = diameter;
        CenterSoftness = centerSoftness;
        _right = Vector3D.CrossProduct(Up, Normal);
        _toWorld = new(_right.X, _right.Y, _right.Z, 0, Up.X, Up.Y, Up.Z, 0,
            Normal.X, Normal.Y, Normal.Z, 0, Center.X, Center.Y, Center.Z, 1);
        var inverse = _toWorld;
        inverse.Invert();
        _toLocal = inverse;
        var half = Thickness / 2;
        _bounds = new MatrixTransform3D(_toWorld).TransformBounds(new(-Radius, -Radius, -half, Diameter, Diameter, Thickness));
    }

    internal Point3D Center { get; }
    internal Vector3D Normal { get; }
    internal double Diameter { get; }
    internal double CenterSoftness { get; }
    internal double Radius => Diameter / 2;
    internal double Thickness => Math.Max(.015, Diameter * .12);

    internal double SoftnessAt(Point3D point)
    {
        var fraction = Math.Min(1, RadialDistance(point) / Radius);
        return CenterSoftness / 100 * (1 - fraction * fraction * (3 - 2 * fraction));
    }

    internal double DepthFromFace(Point3D point) => Vector3D.DotProduct(point - Center, Normal);

    internal double RadialDistance(Point3D point)
    {
        var local = _toLocal.Transform(point);
        return double.Hypot(local.X, local.Y);
    }

    internal static ThrowingGameRoundTarget AtAuthoredAnchor(ThrowingGameLauncherScene scene, Vector3D normal,
        double diameter, double centerSoftness, CancellationToken token)
    {
        var target = new ThrowingGameRoundTarget(scene.Target + (diameter / 2 + GroundClearance) * Up,
            normal, diameter, centerSoftness);
        // A gravity tilt shifts the sampled columns as the upright board is lifted. Keep the horizontal anchor fixed.
        for (var pass = 0; pass < 8; pass++)
        {
            token.ThrowIfCancellationRequested();
            var lift = target.RequiredLift(scene);
            if (lift <= 1e-8) return target;
            target = new(target.Center + lift * Up, normal, diameter, centerSoftness);
        }
        return target;
    }

    private double RequiredLift(ThrowingGameLauncherScene scene)
    {
        var mesh = scene.Mesh;
        var samplesPerMetre = 2 * mesh.LongestSampleAxis / (Math.Min(mesh.SpanX, mesh.SpanZ) * scene.Scale);
        var widthSteps = (int)Math.Clamp(Math.Ceiling(Diameter * samplesPerMetre), 16, 256);
        var depthSteps = (int)Math.Clamp(Math.Ceiling(Thickness * samplesPerMetre), 2, 32);
        var clearance = GroundClearance / scene.Scale;
        var lift = 0d;
        for (var column = 0; column <= widthSteps; column++)
        {
            var x = Radius * (2d * column / widthSteps - 1);
            var y = -Math.Sqrt(Math.Max(0, Radius * Radius - x * x));
            for (var depth = 0; depth <= depthSteps; depth++)
            {
                var world = _toWorld.Transform(new Point3D(x, y, Thickness * ((double)depth / depthSteps - .5)));
                var raw = scene.WorldToScene.Transform(world);
                // The authored center has support. The board may overhang holes or the edge of the scene.
                if (mesh.TryGetHeight(raw.X, raw.Z, out var ground)) lift = Math.Max(lift, ground + clearance - raw.Y);
            }
        }
        return lift / scene.WorldToScene.Transform(Up).Y;
    }

    internal ThrowingGameLauncherContact? Hit(ThrowingGameLauncherPrism prism, Matrix3D pose, Matrix3D inverse,
        Vector3D velocity = default)
    {
        var bounds = Rect3D.Empty;
        foreach (var vertex in prism.Vertices) bounds.Union(pose.Transform(vertex));
        if (!_bounds.IntersectsWith(bounds)) return null;

        var half = Thickness / 2;
        var radiusSquared = Radius * Radius;
        // Clip the prism faces to the target's thickness. The nearest point to the circular axis then gives the radial overlap.
        var closest = new Point3D();
        if (!prism.Contains(inverse.Transform(Center)))
        {
            var toTarget = pose * _toLocal;
            Span<Point3D> vertices = stackalloc Point3D[prism.Vertices.Length];
            for (var index = 0; index < vertices.Length; index++) vertices[index] = toTarget.Transform(prism.Vertices[index]);
            Span<Point3D> polygon = stackalloc Point3D[5];
            Span<Point3D> clipped = stackalloc Point3D[5];
            var minimum = double.PositiveInfinity;

            foreach (var (a, b, c) in prism.Faces)
            {
                polygon[0] = vertices[a];
                polygon[1] = vertices[b];
                polygon[2] = vertices[c];
                var count = ClipDepth(polygon[..3], clipped, half, 1);
                count = ClipDepth(clipped[..count], polygon, half, -1);
                if (count < 3) continue;
                for (var index = 1; index < count - 1; index++)
                {
                    var point = NearestAxis(polygon[0], polygon[index], polygon[index + 1]);
                    var radial = RadialSquared(point);
                    if (radial >= minimum) continue;
                    minimum = radial;
                    closest = point;
                }
                if (minimum == 0) break;
            }
            if (minimum > radiusSquared) return null;
        }

        var pointInWorld = _toWorld.Transform(closest);
        var nearRim = RadialSquared(closest) >= .998 * radiusSquared;
        var approach = Vector3D.DotProduct(velocity, Normal);
        var normal = (Math.Abs(approach) > 1e-8 ? approach > 0 : closest.Z < 0) ? -Normal : Normal;
        if (nearRim && Math.Abs(closest.Z) < .99 * half)
        {
            normal = closest.X * _right + closest.Y * Up;
            normal.Normalize();
        }

        var tip = prism.Part == ThrowingGameProjectilePart.Blade && inverse.Transform(pointInWorld).Y <= .044;
        return new(pointInWorld, normal, prism.Part, tip);
    }

    private static int ClipDepth(ReadOnlySpan<Point3D> input, Span<Point3D> output, double half, int sign)
    {
        if (input.IsEmpty) return 0;
        var written = 0;
        var previous = input[^1];
        var from = previous.Z * sign - half;
        foreach (var next in input)
        {
            var to = next.Z * sign - half;
            if ((from > 0) != (to > 0)) output[written++] = previous + from / (from - to) * (next - previous);
            if (to <= 0) output[written++] = next;
            previous = next;
            from = to;
        }
        return written;
    }

    private static Point3D NearestAxis(Point3D a, Point3D b, Point3D c)
    {
        var ab = b - a;
        var ac = c - a;
        var area = ab.X * ac.Y - ab.Y * ac.X;
        if (Math.Abs(area) > 1e-15)
        {
            var wb = (a.Y * ac.X - a.X * ac.Y) / area;
            var wc = (a.X * ab.Y - a.Y * ab.X) / area;
            if (wb >= 0 && wc >= 0 && wb + wc <= 1) return new(0, 0, a.Z + wb * ab.Z + wc * ac.Z);
        }

        var best = OnEdge(a, ab);
        var alternate = OnEdge(b, c - b);
        if (RadialSquared(alternate) < RadialSquared(best)) best = alternate;
        alternate = OnEdge(c, a - c);
        return RadialSquared(alternate) < RadialSquared(best) ? alternate : best;

        static Point3D OnEdge(Point3D start, Vector3D edge)
        {
            var square = edge.X * edge.X + edge.Y * edge.Y;
            var t = square > 0 ? Math.Clamp(-(start.X * edge.X + start.Y * edge.Y) / square, 0, 1) : 0;
            return start + t * edge;
        }
    }

    private static double RadialSquared(Point3D point) => point.X * point.X + point.Y * point.Y;
}

internal sealed record ThrowingGameRoundTargetPlacement(ThrowingGameRoundTarget Target, ThrowingGameLauncherTrial Trial,
    bool IsReferenceReplay, double ForceKgf);
