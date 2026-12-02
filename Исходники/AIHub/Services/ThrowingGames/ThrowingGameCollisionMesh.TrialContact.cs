using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameCollisionMesh
{
    internal ThrowingGameTrialContact? TrialContact(Point3D center, double radius)
    {
        if (_indices.Length == 0 || center.Y + radius < MinHeight || center.Y - radius > MaxHeight
            || center.X + radius < -SpanX / 2 || center.X - radius > SpanX / 2
            || center.Z + radius < -SpanZ / 2 || center.Z - radius > SpanZ / 2) return null;

        var nearestSquared = radius * radius;
        var nearest = new Vector3D();
        var faceNormal = new Vector3D();
        var startColumn = CellAt(_columns, center.X, SpanX);
        var startRow = CellAt(_rows, center.Z, SpanZ);
        SearchCell(startColumn, startRow);

        // Find the closest actual triangle in the sphere's footprint. Visit the nearest cell first
        // so a large ball over a dense mesh can usually discard most cells before checking faces.
        var reach = Math.Sqrt(nearestSquared);
        var firstColumn = CellAt(_columns, center.X - reach, SpanX);
        var lastColumn = CellAt(_columns, center.X + reach, SpanX);
        var firstRow = CellAt(_rows, center.Z - reach, SpanZ);
        var lastRow = CellAt(_rows, center.Z + reach, SpanZ);
        for (var row = firstRow; row <= lastRow; row++)
        {
            var dz = DistanceToCell(_rows, row, SpanZ, center.Z);
            if (dz * dz >= nearestSquared) continue;
            for (var column = firstColumn; column <= lastColumn; column++)
            {
                if (column == startColumn && row == startRow) continue;
                var dx = DistanceToCell(_columns, column, SpanX, center.X);
                if (dx * dx + dz * dz < nearestSquared) SearchCell(column, row);
            }
        }

        if (faceNormal.LengthSquared == 0) return null;
        var distance = Math.Sqrt(nearestSquared);
        return new(distance > 1e-12 * Math.Min(SpanX, SpanZ) ? nearest / distance : faceNormal, radius - distance);

        void SearchCell(int column, int row)
        {
            var cell = row * (_columns.Length - 1) + column;
            for (var i = _cellOffsets[cell]; i < _cellOffsets[cell + 1]; i += 3)
            {
                var a = Point(_vertices[_indices[i]]);
                var b = Point(_vertices[_indices[i + 1]]);
                var c = Point(_vertices[_indices[i + 2]]);
                var ab = b - a;
                var bc = c - b;
                var ca = a - c;
                var normal = Vector3D.CrossProduct(ab, bc);
                normal.Normalize();
                var signedDistance = Vector3D.DotProduct(center - a, normal);
                if (signedDistance * signedDistance >= nearestSquared) continue;
                var projection = center - normal * signedDistance;
                if (Vector3D.DotProduct(Vector3D.CrossProduct(ab, projection - a), normal) >= 0
                    && Vector3D.DotProduct(Vector3D.CrossProduct(bc, projection - b), normal) >= 0
                    && Vector3D.DotProduct(Vector3D.CrossProduct(ca, projection - c), normal) >= 0)
                {
                    Consider(center - projection, normal);
                    continue;
                }

                Consider(CenterOffsetToEdge(center, a, ab), normal);
                Consider(CenterOffsetToEdge(center, b, bc), normal);
                Consider(CenterOffsetToEdge(center, c, ca), normal);
            }
        }

        void Consider(Vector3D offset, Vector3D normal)
        {
            if (offset.LengthSquared >= nearestSquared) return;
            nearestSquared = offset.LengthSquared;
            nearest = offset;
            faceNormal = normal;
        }
    }

    private static Point3D Point(ThrowingGameCollisionVertex vertex) => new(vertex.X, vertex.Y, vertex.Z);

    private static Vector3D CenterOffsetToEdge(Point3D center, Point3D start, Vector3D edge)
    {
        var offset = center - start;
        var fraction = Math.Clamp(Vector3D.DotProduct(offset, edge) / edge.LengthSquared, 0, 1);
        return offset - edge * fraction;
    }

    private static int CellAt(int[] samples, double position, double span) =>
        FindCell(samples, Math.Clamp(position / span + .5, 0, 1) * samples[^1]);

    private static double DistanceToCell(int[] samples, int index, double span, double position)
    {
        var min = (samples[index] / (double)samples[^1] - .5) * span;
        var max = (samples[index + 1] / (double)samples[^1] - .5) * span;
        return position - Math.Clamp(position, min, max);
    }
}
