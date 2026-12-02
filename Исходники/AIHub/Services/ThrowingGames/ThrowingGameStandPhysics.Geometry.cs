using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameStandPhysics
{
    private static readonly Hull Box = new(
        [new(-.5, -.5, -.5), new(.5, -.5, -.5), new(.5, .5, -.5), new(-.5, .5, -.5),
            new(-.5, -.5, .5), new(.5, -.5, .5), new(.5, .5, .5), new(-.5, .5, .5)],
        [[0, 1, 2, 3], [4, 5, 6, 7], [0, 4, 7, 3], [1, 5, 6, 2], [0, 1, 5, 4], [3, 2, 6, 7]], 0);

    private static readonly Hull Wedge = new(
        [new(-.5, -.5, -.5), new(.5, -.5, -.5), new(.5, .5, -.5),
            new(-.5, -.5, .5), new(.5, -.5, .5), new(.5, .5, .5)],
        [[0, 1, 2], [3, 4, 5], [0, 3, 4, 1], [1, 4, 5, 2], [0, 2, 5, 3]], 0);

    private static readonly Hull Sphere = MakeLathe(12, [(-.5, 0), (-.3535533905932738, .3535533905932738),
        (0, .5), (.3535533905932738, .3535533905932738), (.5, 0)]);
    private static readonly Hull Cylinder = MakeLathe(16, [(-.5, .5), (.5, .5)]);
    private static readonly Hull Disc = MakeLathe(32, [(-.5, .5), (.5, .5)]);
    private static readonly Hull[] ShovelHulls = [.. ThrowingGameLauncherPrism.Parts.Select(prism =>
        new Hull(prism.Vertices, [.. prism.Faces.Select(face => new[] { face.A, face.B, face.C })], 0))];

    private static Hull[] MakePartHulls(ThrowingGamePart part) => [.. part.Primitives.Select(primitive =>
    {
        var shape = primitive.Shape switch
        {
            ThrowingGamePartShape.Sphere => Sphere,
            ThrowingGamePartShape.Cylinder => Cylinder,
            ThrowingGamePartShape.Wedge => Wedge,
            _ => Box
        };
        var transform = ThrowingGamePartSizing.Transform(primitive);
        return new Hull([.. shape.Vertices.Select(transform.Transform)], shape.Faces,
            (primitive.Softness ?? part.Softness) / 100);
    })];

    private static Collider RoundDisc(ThrowingGameRoundTarget target)
    {
        var right = target.Diameter * Vector3D.CrossProduct(Up, target.Normal);
        var facing = target.Thickness * target.Normal;
        var top = -target.Diameter * Up;
        var center = target.Center;
        var transform = new Matrix3D(right.X, right.Y, right.Z, 0, facing.X, facing.Y, facing.Z, 0,
            top.X, top.Y, top.Z, 0, center.X, center.Y, center.Z, 1);
        return new Hull([.. Disc.Vertices.Select(transform.Transform)], Disc.Faces, target.CenterSoftness / 100)
            .At(Matrix3D.Identity);
    }

    private static Hull MakeLathe(int slices, (double Height, double Radius)[] levels)
    {
        var vertices = new List<Point3D>();
        var faces = new List<int[]>();
        var rings = new int[levels.Length][];
        for (var level = 0; level < levels.Length; level++)
        {
            var (height, radius) = levels[level];
            var count = radius > 0 ? slices : 1;
            var ring = rings[level] = new int[count];
            for (var slice = 0; slice < count; slice++)
            {
                var (sin, cos) = Math.SinCos(2 * Math.PI * slice / slices);
                ring[slice] = vertices.Count;
                vertices.Add(new(radius * cos, height, radius * sin));
            }
        }

        if (rings[0].Length > 1) faces.Add(rings[0]);
        if (rings[^1].Length > 1) faces.Add(rings[^1]);
        for (var level = 1; level < rings.Length; level++)
        {
            var lower = rings[level - 1];
            var upper = rings[level];
            for (var slice = 0; slice < slices; slice++)
            {
                var next = (slice + 1) % slices;
                faces.Add(lower.Length == 1 ? [lower[0], upper[slice], upper[next]]
                    : upper.Length == 1 ? [lower[slice], lower[next], upper[0]]
                    : [lower[slice], lower[next], upper[next], upper[slice]]);
            }
        }
        return new([.. vertices], [.. faces], 0);
    }

    private static bool Overlap(Collider first, Collider second, out Contact contact)
    {
        contact = default;
        if (!first.Bounds.IntersectsWith(second.Bounds)) return false;
        var depth = double.PositiveInfinity;
        var normal = new Vector3D();
        var midpoint = 0d;
        foreach (var axis in first.Normals)
            if (!TestAxis(axis)) return false;
        foreach (var axis in second.Normals)
            if (!TestAxis(axis)) return false;
        foreach (var a in first.Edges)
            foreach (var b in second.Edges)
                if (!TestAxis(Vector3D.CrossProduct(a, b))) return false;

        var area = first.Bounds;
        area.Intersect(second.Bounds);
        var point = CenterOf(area);
        point += (midpoint - Projection(point, normal)) * normal;
        contact = new(point, normal, depth);
        return true;

        bool TestAxis(Vector3D axis)
        {
            if (axis.LengthSquared < 1e-10) return true;
            axis.Normalize();
            Project(first.Vertices, axis, out var aMin, out var aMax);
            Project(second.Vertices, axis, out var bMin, out var bMax);
            var forward = aMax - bMin;
            var backward = bMax - aMin;
            if (forward < 0 || backward < 0) return false;
            var overlap = Math.Min(forward, backward);
            if (overlap >= depth) return true;
            depth = overlap;
            normal = forward <= backward ? axis : -axis;
            midpoint = forward <= backward ? (aMax + bMin) / 2 : -(bMax + aMin) / 2;
            return true;
        }
    }

    private static void Project(Point3D[] vertices, Vector3D axis, out double minimum, out double maximum)
    {
        minimum = maximum = Projection(vertices[0], axis);
        for (var i = 1; i < vertices.Length; i++)
        {
            var value = Projection(vertices[i], axis);
            minimum = Math.Min(minimum, value);
            maximum = Math.Max(maximum, value);
        }
    }

    private static double Projection(Point3D point, Vector3D axis) => point.X * axis.X + point.Y * axis.Y + point.Z * axis.Z;
    private static Point3D CenterOf(Rect3D bounds) => bounds.Location + .5 * new Vector3D(bounds.SizeX, bounds.SizeY, bounds.SizeZ);

    private readonly record struct Contact(Point3D Point, Vector3D Normal, double Depth);
    private sealed record Collider(Point3D[] Vertices, Vector3D[] Normals, Vector3D[] Edges, Rect3D Bounds, double Softness);

    private sealed class Hull
    {
        private readonly Vector3D[] _normals;
        private readonly Vector3D[] _edges;
        private readonly double _softness;

        internal Hull(Point3D[] vertices, int[][] faces, double softness)
        {
            Vertices = vertices;
            Faces = faces;
            _softness = softness;
            var normals = new List<Vector3D>();
            var edges = new List<Vector3D>();
            foreach (var face in faces)
            {
                var origin = vertices[face[0]];
                AddDirection(normals, Vector3D.CrossProduct(vertices[face[1]] - origin, vertices[face[2]] - origin));
                for (var index = 0; index < face.Length; index++)
                    AddDirection(edges, vertices[face[index]] - vertices[face[(index + 1) % face.Length]]);
            }
            _normals = [.. normals];
            _edges = [.. edges];
        }

        internal Point3D[] Vertices { get; }
        internal int[][] Faces { get; }

        internal Collider At(Matrix3D pose)
        {
            var vertices = new Point3D[Vertices.Length];
            var bounds = Rect3D.Empty;
            for (var i = 0; i < vertices.Length; i++)
            {
                vertices[i] = pose.Transform(Vertices[i]);
                bounds.Union(vertices[i]);
            }

            var normals = new Vector3D[_normals.Length];
            var edges = new Vector3D[_edges.Length];
            // Part poses are rigid. The very short interpolation between adjacent shovel poses is nearly rigid.
            for (var i = 0; i < normals.Length; i++) normals[i] = pose.Transform(_normals[i]);
            for (var i = 0; i < edges.Length; i++) edges[i] = pose.Transform(_edges[i]);
            return new(vertices, normals, edges, bounds, _softness);
        }

        private static void AddDirection(List<Vector3D> list, Vector3D direction)
        {
            if (direction.LengthSquared < 1e-16) return;
            direction.Normalize();
            if (!list.Any(axis => Math.Abs(Vector3D.DotProduct(axis, direction)) > 1 - 1e-9)) list.Add(direction);
        }
    }
}
