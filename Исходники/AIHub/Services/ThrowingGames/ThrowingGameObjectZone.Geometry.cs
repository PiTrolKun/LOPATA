using System.Diagnostics.CodeAnalysis;

namespace AIHub.Services.ThrowingGames;

internal sealed partial record ThrowingGameObjectZone
{
    private const double Epsilon = 1e-10;

    internal static bool TryCreate(ThrowingGameZonePurpose purpose, ThrowingGameZoneShape shape,
        IReadOnlyList<ThrowingGameZonePoint> picks, double widthToDepth, [NotNullWhen(true)] out ThrowingGameObjectZone? zone)
    {
        zone = null;
        if (!Enum.IsDefined(purpose) || picks is null || picks.Count > MaximumVertices
            || picks.Any(pick => !pick.IsValid)) return false;

        ThrowingGameZonePoint[] vertices;
        if (shape == ThrowingGameZoneShape.Polygon)
        {
            vertices = [.. picks];
        }
        else
        {
            if (picks.Count != 2 || widthToDepth is not (> 0 and < double.PositiveInfinity)) return false;
            var first = picks[0];
            var second = picks[1];
            vertices = shape switch
            {
                ThrowingGameZoneShape.Rectangle => [first, new(second.X, first.Z), second, new(first.X, second.Z)],
                ThrowingGameZoneShape.Square => Square(first, second, widthToDepth),
                ThrowingGameZoneShape.Circle => Circle(first, second, widthToDepth),
                _ => []
            };
        }

        var candidate = new ThrowingGameObjectZone(purpose, shape, vertices);
        if (!candidate.IsValid) return false;
        zone = candidate;
        return true;
    }

    internal int[] Triangulate()
    {
        if (!IsValid) return [];
        var orientation = Math.Sign(SignedArea(Vertices));
        var pending = Enumerable.Range(0, Vertices.Length).ToList();
        var triangles = new List<int>((Vertices.Length - 2) * 3);
        while (pending.Count > 3)
        {
            if (!RemoveEar()) return [];
        }

        if (Math.Abs(Turn(Vertices[pending[0]], Vertices[pending[1]], Vertices[pending[2]])) > Epsilon)
            AddTriangle(pending[0], pending[1], pending[2]);
        return [.. triangles];

        bool RemoveEar()
        {
            for (var index = 0; index < pending.Count; index++)
            {
                var previous = pending[(index + pending.Count - 1) % pending.Count];
                var current = pending[index];
                var next = pending[(index + 1) % pending.Count];
                var a = Vertices[previous];
                var b = Vertices[current];
                var c = Vertices[next];
                var turn = orientation * Turn(a, b, c);
                if (Math.Abs(turn) <= Epsilon && OnSegment(a, c, b))
                {
                    pending.RemoveAt(index);
                    return true;
                }

                if (turn <= Epsilon) continue;
                var blocked = pending.Any(other => other != previous && other != current && other != next
                    && InTriangle(Vertices[other], a, b, c, orientation));
                if (blocked) continue;
                AddTriangle(previous, current, next);
                pending.RemoveAt(index);
                return true;
            }
            return false;
        }

        void AddTriangle(int a, int b, int c)
        {
            // Clockwise in X/Z gives the support face a positive Y normal.
            triangles.Add(a);
            triangles.Add(orientation < 0 ? b : c);
            triangles.Add(orientation < 0 ? c : b);
        }
    }

    private static ThrowingGameZonePoint[] Square(ThrowingGameZonePoint first, ThrowingGameZonePoint second, double ratio)
    {
        var centerX = (first.X + second.X) / 2;
        var centerZ = (first.Z + second.Z) / 2;
        var offsetX = (first.Z - second.Z) / (2 * ratio);
        var offsetZ = (second.X - first.X) / 2 * ratio;
        return [first, RoundedPoint(centerX + offsetX, centerZ + offsetZ), second,
            RoundedPoint(centerX - offsetX, centerZ - offsetZ)];
    }

    private static ThrowingGameZonePoint[] Circle(ThrowingGameZonePoint center, ThrowingGameZonePoint edge, double ratio)
    {
        var radiusZ = double.Hypot((edge.X - center.X) * ratio, edge.Z - center.Z);
        var radiusX = radiusZ / ratio;
        return [.. Enumerable.Range(0, CircleVertices).Select(index =>
        {
            var angle = 2 * Math.PI * index / CircleVertices;
            return RoundedPoint(center.X + radiusX * Math.Cos(angle), center.Z + radiusZ * Math.Sin(angle));
        })];
    }

    private static ThrowingGameZonePoint RoundedPoint(double x, double z) => new(AllowRounding(x), AllowRounding(z));

    private static double AllowRounding(double coordinate) =>
        coordinate is >= -Epsilon and <= 1 + Epsilon ? Math.Clamp(coordinate, 0, 1) : coordinate;

    private static bool ValidContour(ThrowingGameZonePoint[] vertices)
    {
        if (vertices.Any(vertex => !vertex.IsValid) || Math.Abs(SignedArea(vertices)) <= Epsilon) return false;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Length];
            for (var j = i + 1; j < vertices.Length; j++)
            {
                var c = vertices[j];
                if (Math.Abs(a.X - c.X) <= Epsilon && Math.Abs(a.Z - c.Z) <= Epsilon) return false;
                if (j == i + 1 || (i == 0 && j == vertices.Length - 1)) continue;
                if (Intersects(a, b, c, vertices[(j + 1) % vertices.Length])) return false;
            }
        }
        return true;
    }

    private static double SignedArea(ThrowingGameZonePoint[] vertices)
    {
        var sum = 0d;
        for (var i = 0; i < vertices.Length; i++)
        {
            var a = vertices[i];
            var b = vertices[(i + 1) % vertices.Length];
            sum += a.X * b.Z - a.Z * b.X;
        }
        return sum / 2;
    }

    private static double Turn(ThrowingGameZonePoint a, ThrowingGameZonePoint b, ThrowingGameZonePoint c) =>
        (b.X - a.X) * (c.Z - a.Z) - (b.Z - a.Z) * (c.X - a.X);

    private static bool Intersects(ThrowingGameZonePoint a, ThrowingGameZonePoint b,
        ThrowingGameZonePoint c, ThrowingGameZonePoint d)
    {
        var abC = Turn(a, b, c);
        var abD = Turn(a, b, d);
        var cdA = Turn(c, d, a);
        var cdB = Turn(c, d, b);
        return (Opposite(abC, abD) && Opposite(cdA, cdB))
            || (Math.Abs(abC) <= Epsilon && OnSegment(a, b, c))
            || (Math.Abs(abD) <= Epsilon && OnSegment(a, b, d))
            || (Math.Abs(cdA) <= Epsilon && OnSegment(c, d, a))
            || (Math.Abs(cdB) <= Epsilon && OnSegment(c, d, b));
    }

    private static bool Opposite(double a, double b) => a > Epsilon && b < -Epsilon || b > Epsilon && a < -Epsilon;

    private static bool OnSegment(ThrowingGameZonePoint a, ThrowingGameZonePoint b, ThrowingGameZonePoint point) =>
        point.X >= Math.Min(a.X, b.X) - Epsilon && point.X <= Math.Max(a.X, b.X) + Epsilon
        && point.Z >= Math.Min(a.Z, b.Z) - Epsilon && point.Z <= Math.Max(a.Z, b.Z) + Epsilon;

    private static bool InTriangle(ThrowingGameZonePoint point, ThrowingGameZonePoint a, ThrowingGameZonePoint b,
        ThrowingGameZonePoint c, int orientation) => orientation * Turn(a, b, point) >= -Epsilon
        && orientation * Turn(b, c, point) >= -Epsilon && orientation * Turn(c, a, point) >= -Epsilon;
}
