using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameLauncherTarget(IEnumerable<Matrix3D> transforms)
{
    private readonly Part[] _parts = [.. transforms.Select(transform => new Part(transform))];

    internal ThrowingGameLauncherContact? Hit(ThrowingGameLauncherPrism prism, Matrix3D pose, Matrix3D inverse)
    {
        var bounds = Rect3D.Empty;
        foreach (var vertex in prism.Vertices) bounds.Union(pose.Transform(vertex));
        Span<Point3D> points = stackalloc Point3D[prism.Vertices.Length];
        foreach (var part in _parts)
        {
            if (!part.Bounds.IntersectsWith(bounds)) continue;
            var localCenter = inverse.Transform(part.Center);
            if (prism.Contains(localCenter)) return MakeContact(localCenter);
            var toPart = pose * part.WorldToPart;
            for (var index = 0; index < points.Length; index++) points[index] = toPart.Transform(prism.Vertices[index]);
            foreach (var (a, b, c) in prism.Faces)
            {
                if (!NearestToOrigin(points[a], points[b], points[c], out var nearest)) continue;
                return MakeContact(inverse.Transform(part.PartToWorld.Transform(nearest)));
            }

            ThrowingGameLauncherContact MakeContact(Point3D local)
            {
                var tip = prism.Part == ThrowingGameProjectilePart.Blade && local.Y <= .044;
                var point = pose.Transform(local);
                var from = point - part.Center;
                var normal = from.LengthSquared > 1e-10 ? from / from.Length : new Vector3D(0, 1, 0);
                return new(point, normal, prism.Part, tip);
            }
        }
        return null;
    }

    private sealed class Part
    {
        internal Part(Matrix3D transform)
        {
            PartToWorld = transform;
            Bounds = new MatrixTransform3D(transform).TransformBounds(new(-1, -1, -1, 2, 2, 2));
            Center = transform.Transform(new Point3D());
            transform.Invert();
            WorldToPart = transform;
        }

        internal Point3D Center { get; }
        internal Rect3D Bounds { get; }
        internal Matrix3D PartToWorld { get; }
        internal Matrix3D WorldToPart { get; }
    }

    private static bool NearestToOrigin(Point3D a, Point3D b, Point3D c, out Point3D nearest)
    {
        var ab = b - a;
        var bc = c - b;
        var ca = a - c;
        var normal = Vector3D.CrossProduct(ab, bc);
        var square = normal.LengthSquared;
        if (square > 1e-16)
        {
            var projected = (Point3D)(normal * (Vector3D.DotProduct((Vector3D)a, normal) / square));
            if (Inside(ab, projected - a) && Inside(bc, projected - b) && Inside(ca, projected - c))
            {
                nearest = projected;
                return ((Vector3D)nearest).LengthSquared <= 1;
            }
        }
        nearest = Edge(a, ab);
        var alternative = Edge(b, bc);
        if (((Vector3D)alternative).LengthSquared < ((Vector3D)nearest).LengthSquared) nearest = alternative;
        alternative = Edge(c, ca);
        if (((Vector3D)alternative).LengthSquared < ((Vector3D)nearest).LengthSquared) nearest = alternative;
        return ((Vector3D)nearest).LengthSquared <= 1;

        bool Inside(Vector3D side, Vector3D offset) => Vector3D.DotProduct(Vector3D.CrossProduct(side, offset), normal) >= 0;
        static Point3D Edge(Point3D origin, Vector3D edge) => origin + edge * (edge.LengthSquared < 1e-16 ? 0
            : Math.Clamp(-Vector3D.DotProduct((Vector3D)origin, edge) / edge.LengthSquared, 0, 1));
    }
}
