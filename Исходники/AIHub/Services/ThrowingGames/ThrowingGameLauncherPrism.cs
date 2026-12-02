using System.Windows.Media.Media3D;
using Vector = System.Windows.Vector;

namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameLauncherPrism
{
    private readonly (Vector3D Axis, double Limit)[] _planes;
    internal static readonly ThrowingGameLauncherPrism[] Parts = [.. ThrowingGameProjectileGeometry.Hulls.Select(hull => new ThrowingGameLauncherPrism(hull))];

    private ThrowingGameLauncherPrism(ThrowingGameProjectileHull hull)
    {
        Part = hull.Part;
        Vertices = [.. hull.Vertices()];
        var outline = hull.Outline;
        var sign = Vector.CrossProduct(outline[1] - outline[0], outline[2] - outline[0]) > 0 ? 1 : -1;
        _planes = new (Vector3D, double)[outline.Length + 2];
        _planes[0] = (new(0, 0, 1), hull.Thickness / 2);
        _planes[1] = (new(0, 0, -1), hull.Thickness / 2);
        var triangles = new List<(int, int, int)>();
        for (var index = 0; index < outline.Length; index++)
        {
            var a = outline[index];
            var next = (index + 1) % outline.Length;
            var edge = outline[next] - a;
            var outward = new Vector3D(sign * edge.Y, -sign * edge.X, 0);
            outward.Normalize();
            _planes[index + 2] = (outward, outward.X * a.X + outward.Y * a.Y);
            triangles.Add((2 * index, 2 * index + 1, 2 * next));
            triangles.Add((2 * next, 2 * index + 1, 2 * next + 1));
            if (index is > 0 && index < outline.Length - 1)
            {
                triangles.Add((0, 2 * index, 2 * next));
                triangles.Add((1, 2 * index + 1, 2 * next + 1));
            }
        }
        Faces = [.. triangles];
    }

    internal Point3D[] Vertices { get; }
    internal (int A, int B, int C)[] Faces { get; }
    internal ThrowingGameProjectilePart Part { get; }

    internal bool Contains(Point3D point)
    {
        foreach (var (axis, limit) in _planes)
            if (Projection(point, axis) > limit + 1e-8) return false;
        return true;
    }

    internal bool ClipTriangle(Point3D a, Point3D b, Point3D c, out Point3D contact)
    {
        contact = default;
        Span<Point3D> polygon = stackalloc Point3D[16];
        Span<Point3D> clipped = stackalloc Point3D[16];
        polygon[0] = a;
        polygon[1] = b;
        polygon[2] = c;
        var count = 3;
        foreach (var (axis, limit) in _planes)
        {
            var written = 0;
            var previous = polygon[count - 1];
            var from = Projection(previous, axis) - limit;
            for (var index = 0; index < count; index++)
            {
                var next = polygon[index];
                var to = Projection(next, axis) - limit;
                if ((from > 1e-8) != (to > 1e-8))
                    clipped[written++] = previous + Math.Clamp(from / (from - to), 0, 1) * (next - previous);
                if (to <= 1e-8) clipped[written++] = next;
                previous = next;
                from = to;
            }
            if (written == 0) return false;
            clipped[..written].CopyTo(polygon);
            count = written;
        }
        contact = polygon[0];
        for (var index = 1; index < count; index++)
            if (polygon[index].Y < contact.Y) contact = polygon[index];
        return true;
    }

    private static double Projection(Point3D point, Vector3D axis) => Vector3D.DotProduct((Vector3D)point, axis);
}
