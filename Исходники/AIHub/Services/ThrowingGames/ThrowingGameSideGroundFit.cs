using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameSideGroundFit
{
    private const int MinimumSupportPoints = 24;
    private const int PlaneTrials = 128;
    private const double MinimumVerticalNormal = .55;

    internal static ThrowingGameSideGround? Find(ThrowingGameSideDepth depth, List<Point3D> support, double middleDepth,
        CancellationToken token)
    {
        if (support.Count < MinimumSupportPoints) return null;
        var medianZ = support.Select(point => point.Z).Order().ElementAt(support.Count / 2);
        var tolerance = .012 * medianZ;
        var random = new Random(32);
        Vector3D normal = new();
        var datum = 0d;
        var bestCount = 0;
        for (var trial = 0; trial < PlaneTrials; trial++)
        {
            token.ThrowIfCancellationRequested();
            var a = support[random.Next(support.Count)];
            var b = support[random.Next(support.Count)];
            var c = support[random.Next(support.Count)];
            var candidate = Vector3D.CrossProduct(b - a, c - a);
            if (candidate.LengthSquared < 1e-14 * medianZ * medianZ * medianZ * medianZ) continue;
            candidate.Normalize();
            if (Math.Abs(candidate.Y) < MinimumVerticalNormal) continue;
            var offset = Dot(candidate, a);
            var inliers = 0;
            foreach (var point in support)
                if (Math.Abs(Dot(candidate, point) - offset) <= tolerance) inliers++;

            if (inliers <= bestCount) continue;
            (normal, datum, bestCount) = (candidate, offset, inliers);
        }

        if (bestCount < Math.Max(MinimumSupportPoints, .45 * support.Count)) return null;
        var accepted = support.Where(point => Math.Abs(Dot(normal, point) - datum) <= tolerance).ToArray();
        // A narrow strip can describe a local surface but cannot anchor the line across the frame.
        var imageSpread = accepted.Max(point => point.X / point.Z) - accepted.Min(point => point.X / point.Z);
        if (imageSpread * depth.Fx < .15 * (depth.CameraU(1) - depth.CameraU(0))) return null;
        if (Refine(accepted, out var refinedNormal, out var refinedDatum))
            (normal, datum) = (refinedNormal, refinedDatum);

        double ProjectV(double u)
        {
            var cameraV = depth.Cy + depth.Fy / normal.Y
                * (datum / middleDepth - normal.Z - normal.X * (depth.CameraU(u) - depth.Cx) / depth.Fx);
            return depth.CropV(cameraV);
        }

        return ClipToFrame(ProjectV(0), ProjectV(1));
    }

    internal static ThrowingGameSideGround? FindMarkedEdge(int[] firstRows, int height)
    {
        var start = 0;
        var bestStart = 0;
        var bestLength = 0;
        for (var x = 0; x <= firstRows.Length; x++)
        {
            if (x != firstRows.Length && firstRows[x] >= 0) continue;
            if (x - start > bestLength) (bestStart, bestLength) = (start, x - start);
            start = x + 1;
        }

        if (bestLength < 3 || (double)bestLength / firstRows.Length < .05) return null;
        var end = bestStart + bestLength;
        var flank = Math.Max(1, bestLength / 5);
        var left = firstRows.Skip(bestStart).Take(flank).Order().ElementAt(flank / 2);
        var right = firstRows.Skip(end - flank).Take(flank).Order().ElementAt(flank / 2);
        var slope = (right - left) / (double)(bestLength - flank);
        var y1 = left - slope * flank / 2;
        var y2 = y1 + slope * bestLength;
        var tolerance = Math.Max(2, height * .025);
        var matches = 0;
        for (var x = bestStart; x < end; x++)
            if (Math.Abs(firstRows[x] - (y1 + slope * (x - bestStart + .5))) <= tolerance) matches++;

        // A short, irregular brush trace does not justify placing a floor across empty space.
        if (matches < bestLength * .7 || Math.Abs(slope) > 1.5) return null;
        var ground = new ThrowingGameSideGround((double)bestStart / firstRows.Length, Math.Clamp(y1 / height, 0, 1),
            (double)end / firstRows.Length, Math.Clamp(y2 / height, 0, 1));
        return ground.IsValid ? ground : null;
    }

    private static double Dot(Vector3D normal, Point3D point) =>
        normal.X * point.X + normal.Y * point.Y + normal.Z * point.Z;

    private static bool Refine(Point3D[] samples, out Vector3D normal, out double datum)
    {
        normal = default;
        datum = 0;
        var mean = new Point3D(samples.Average(point => point.X), samples.Average(point => point.Y),
            samples.Average(point => point.Z));
        double xx = 0, xz = 0, zz = 0, xy = 0, zy = 0;
        foreach (var point in samples)
        {
            var centered = point - mean;
            xx += centered.X * centered.X;
            xz += centered.X * centered.Z;
            zz += centered.Z * centered.Z;
            xy += centered.X * centered.Y;
            zy += centered.Z * centered.Y;
        }

        var determinant = xx * zz - xz * xz;
        if (!(determinant > 1e-9 * xx * zz)) return false;
        normal = new(-(xy * zz - zy * xz) / determinant, 1, -(zy * xx - xy * xz) / determinant);
        normal.Normalize();
        datum = Dot(normal, mean);
        return normal.Y >= MinimumVerticalNormal;
    }

    private static ThrowingGameSideGround? ClipToFrame(double left, double right)
    {
        if (!double.IsFinite(left) || !double.IsFinite(right) || Math.Min(left, right) > 1 || Math.Max(left, right) < 0)
            return null;

        var leftY = Math.Clamp(left, 0, 1);
        var rightY = Math.Clamp(right, 0, 1);
        var ground = new ThrowingGameSideGround(left == leftY ? 0 : (leftY - left) / (right - left), leftY,
            right == rightY ? 1 : (rightY - left) / (right - left), rightY);
        return ground.IsValid ? ground : null;
    }
}
