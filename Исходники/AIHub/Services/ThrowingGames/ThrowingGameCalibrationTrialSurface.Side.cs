using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationTrialSurface
{
    internal ThrowingGameTrialContact? SideObstacleContact(Point3D point, double radius)
    {
        var obstacle = _hasSideObstacles ? SideContact(_side!, point, radius, useSideDepth: true) : null;
        var ribbonOffset = point.Z - Math.Clamp(point.Z, SideBackgroundZ, SideForegroundZ);
        var wall = SideRibbonContact(SideWallContact(point, radius), radius, ribbonOffset, ground: false);
        return wall is { } edge && (obstacle is null || edge.Depth > obstacle.Value.Depth) ? edge : obstacle;
    }

    private double? SideSupport(ThrowingGameSideCollisionData data, double u, double v)
    {
        var obstacle = _hasSideObstacles ? FindSideFloor(data, u, v) : null;
        if (SideAssembly?.Ground is not { } ground
            || u < Math.Min(ground.X1, ground.X2) || u > Math.Max(ground.X1, ground.X2))
            return obstacle;

        var support = ground.At(u);
        return obstacle is { } edge ? Math.Min(support, edge) : support;
    }

    private ThrowingGameTrialContact? SideGroundContact(Point3D center, double radius)
    {
        if (SideGroundEndpoints() is not { } bounds) return null;
        var (start, end) = bounds;
        var line = end - start;
        var length = line.Length;
        var tangent = line / length;
        var normal = new Vector3D(-tangent.Y, tangent.X, 0);

        var offset = new Vector3D(center.X - start.X, center.Y - start.Y, 0);
        var position = Vector3D.DotProduct(offset, tangent);
        var separation = Vector3D.DotProduct(offset, normal);
        if (position >= 0 && position <= length)
            return separation > -radius && separation < radius ? new(normal, radius - separation) : null;

        // The ball can touch either end of the segment, while the slope stays finite.
        if (separation < 0) return null;
        var towardsCenter = offset - tangent * Math.Clamp(position, 0, length);
        var distance = towardsCenter.Length;
        if (distance >= radius) return null;
        return new(distance > 1e-12 * Scale ? towardsCenter / distance : normal, radius - distance);
    }

    private bool SideOutsideScene(Point3D center, double radius)
    {
        if (SideAssembly is null) return false;
        if (Math.Abs(center.X) > SpanX / 2 + radius || center.Y + radius < -SpanV / 2) return true;
        if (SideGroundEndpoints() is not { } bounds) return false;
        var (left, right) = bounds;
        return center.X + radius < left.X && center.Y + radius < left.Y
            || center.X - radius > right.X && center.Y + radius < right.Y;
    }

    private ThrowingGameTrialContact? SideWallContact(Point3D center, double radius)
    {
        if (SideAssembly?.Data.Settings.CloseFloorEdges != true || SideGroundEndpoints() is not { } bounds) return null;
        var (left, right) = bounds;
        var leftHit = Touch(left, 1);
        var rightHit = Touch(right, -1);
        return rightHit is { } rightEdge && (leftHit is null || rightEdge.Depth > leftHit.Value.Depth) ? rightEdge : leftHit;

        ThrowingGameTrialContact? Touch(Point3D endpoint, double inward)
        {
            var nearestY = Math.Clamp(center.Y, endpoint.Y, SpanV / 2);
            var offset = new Vector3D(center.X - endpoint.X, center.Y - nearestY, 0);
            var distance = offset.Length;
            if (distance >= radius) return null;
            var normal = distance > 1e-12 * Scale ? offset / distance : new Vector3D(inward, 0, 0);
            return new(normal, radius - distance);
        }
    }

    private (Point3D Left, Point3D Right)? SideGroundEndpoints()
    {
        if (SideAssembly?.Ground is not { } ground) return null;
        var first = new Point3D((ground.X1 - .5) * SpanX, (.5 - ground.Y1) * SpanV, 0);
        var second = new Point3D((ground.X2 - .5) * SpanX, (.5 - ground.Y2) * SpanV, 0);
        return first.X <= second.X ? (first, second) : (second, first);
    }

    private static ThrowingGameTrialContact? SideRibbonContact(ThrowingGameTrialContact? planar,
        double radius, double ribbonOffset, bool ground)
    {
        if (ribbonOffset == 0 || planar is not { } contact) return planar;
        var distanceInPlane = radius - contact.Depth;
        // A ball that has already fallen below the ribbon cannot be pushed upward through its lip.
        if (ground && distanceInPlane < 0) return null;
        var offset = distanceInPlane * contact.Normal + new Vector3D(0, 0, ribbonOffset);
        var distance = offset.Length;
        return distance < radius ? new(offset / distance, radius - distance) : null;
    }

    private static double? FindSideFloor(ThrowingGameSideCollisionData data, double u, double v)
    {
        var x = Math.Min(data.Width - 1, (int)(u * data.Width));
        var y = Math.Min(data.Height - 1, (int)(v * data.Height));
        var column = x + y * data.Width;
        if (data.Middle[column] == 1)
        {
            // A click in the silhouette selects the upper edge of that same solid span.
            while (y > 0 && data.Middle[column - data.Width] == 1)
            {
                y--;
                column -= data.Width;
            }
        }
        else
        {
            while (y < data.Height && data.Middle[column] == 0)
            {
                y++;
                column += data.Width;
            }
        }

        return y < data.Height ? (double)y / data.Height : null;
    }

    private ThrowingGameTrialContact? SideContact(ThrowingGameSideCollisionData data, Point3D center, double radius,
        bool useSideDepth)
    {
        var u = center.X / SpanX + .5;
        var v = .5 - center.Y / SpanV;
        if (center.X + radius < -SpanX / 2 || center.X - radius > SpanX / 2
            || center.Y + radius < -SpanV / 2 || center.Y - radius > SpanV / 2) return null;

        var z = useSideDepth ? center.Z : 0;
        if (Math.Abs(z) >= radius) return null;
        var inside = data.IsSolid(u, v);
        if (inside && z != 0) return new(new Vector3D(0, 0, Math.Sign(z)), radius - Math.Abs(z));
        var nearest = new Vector3D();
        var distanceSquared = double.PositiveInfinity;
        var normal = new Vector3D();
        var range = Math.Sqrt(radius * radius - z * z);
        ScanEdges(range);
        // A center on the solid side can be farther from its boundary than its radius.
        while (inside && distanceSquared > range * range)
        {
            range *= 2;
            ScanEdges(range);
        }

        var distance = Math.Sqrt(distanceSquared + z * z);
        if (!inside && distance >= radius) return null;
        if (distance > 1e-12 * Scale)
            normal = (nearest + new Vector3D(0, 0, z)) * ((inside ? -1 : 1) / distance);
        return new(normal, inside ? radius + distance : radius - distance);

        void ScanEdges(double search)
        {
            var minimumX = Cell(u - search / SpanX, data.Width);
            var maximumX = Cell(u + search / SpanX, data.Width);
            var minimumY = Cell(v - search / SpanV, data.Height);
            var maximumY = Cell(v + search / SpanV, data.Height);
            var pixelX = SpanX / data.Width;
            var pixelY = SpanV / data.Height;
            for (var y = minimumY; y <= maximumY; y++)
            for (var x = minimumX; x <= maximumX; x++)
            {
                var index = y * data.Width + x;
                if (data.Middle[index] == 0) continue;
                var leftEdge = x == 0 || data.Middle[index - 1] == 0;
                var rightEdge = x == data.Width - 1 || data.Middle[index + 1] == 0;
                var topEdge = y == 0 || data.Middle[index - data.Width] == 0;
                var bottomEdge = y == data.Height - 1 || data.Middle[index + data.Width] == 0;
                if (!(leftEdge || rightEdge || topEdge || bottomEdge)) continue;
                var left = x * pixelX - SpanX / 2;
                var right = (x + 1) * pixelX - SpanX / 2;
                var top = SpanV / 2 - y * pixelY;
                var bottom = SpanV / 2 - (y + 1) * pixelY;
                var vertical = Math.Clamp(center.Y, bottom, top);
                var horizontal = Math.Clamp(center.X, left, right);
                if (leftEdge) Consider(left, vertical, new(-1, 0, 0));
                if (rightEdge) Consider(right, vertical, new(1, 0, 0));
                if (topEdge) Consider(horizontal, top, new(0, 1, 0));
                if (bottomEdge) Consider(horizontal, bottom, new(0, -1, 0));
            }
        }

        void Consider(double edgeX, double edgeY, Vector3D outward)
        {
            var difference = new Vector3D(center.X - edgeX, center.Y - edgeY, 0);
            if (difference.LengthSquared >= distanceSquared) return;
            distanceSquared = difference.LengthSquared;
            nearest = difference;
            normal = outward;
        }

        static int Cell(double normalized, int length) =>
            Math.Min(length - 1, (int)(Math.Clamp(normalized, 0, 1) * length));
    }
}
