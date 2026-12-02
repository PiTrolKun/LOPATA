using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameLauncherAvailability { Ready, NoSurface, NoMarkers, NoSupport, StartOutside }

internal sealed class ThrowingGameLauncherScene
{
    private readonly ThrowingGameZonePoint[] _boundary;
    private readonly double _startHeight;
    private readonly Vector3D _runVector;
    private readonly double _clearance;

    private ThrowingGameLauncherScene(ThrowingGameCollisionMesh mesh, ThrowingGameDirectedShotMarkers marks,
        ThrowingGameObjectZone zone, ThrowingGameCalibrationPose calibration, double scale, ThrowingGameTopObjectSizes sizes)
    {
        Mesh = mesh;
        var transform = Matrix3D.Identity;
        transform.Scale(new(scale, scale, scale));
        transform.Append(calibration.Gravity?.SceneToLevel ?? Matrix3D.Identity);
        SceneToWorld = transform;
        transform.Invert();
        WorldToScene = transform;
        Scale = scale;
        Sizes = sizes;
        Calibration = calibration;
        Source = marks.Floor;
        Target = SceneToWorld.Transform(marks.Goal);
        _startHeight = marks.Floor.Y;
        var direction = marks.Goal - marks.Floor;
        direction.Y = 0;
        direction.Normalize();
        _runVector = direction / scale;
        var forward = SceneToWorld.Transform(_runVector);
        forward.Y = 0;
        forward.Normalize();
        Forward = forward;
        _boundary = [.. zone.Vertices.Select(point => new ThrowingGameZonePoint(
            (point.X - .5) * mesh.SpanX * scale, (point.Z - .5) * mesh.SpanZ * scale))];
        Zone = zone;
        _clearance = Math.Clamp(MarginAt(Source) * .65, 0, ThrowerHeight * .16);
        var distance = (new Vector3D(marks.Goal.X - Source.X, 0, marks.Goal.Z - Source.Z)).Length * scale;
        Run = new(FindRunDistance(Math.Max(0, distance - TargetHeight * .20)));
    }

    internal ThrowingGameCollisionMesh Mesh { get; }
    internal ThrowingGameObjectZone Zone { get; }
    internal ThrowingGameCalibrationPose Calibration { get; }
    internal Point3D Source { get; }
    internal Point3D Start => FootAt(0);
    internal Point3D Target { get; }
    private ThrowingGameTopObjectSizes Sizes { get; }
    internal double ShovelLength => Sizes.ShovelLength;
    internal double ThrowerHeight => Sizes.ThrowerHeight;
    internal double TargetHeight => Sizes.OpponentHeight;
    internal double ModelScale => ShovelLength / ThrowingGameLauncherAnimation.ShovelLength;
    internal double Scale { get; }
    internal Vector3D Forward { get; }
    internal Matrix3D SceneToWorld { get; }
    internal Matrix3D WorldToScene { get; }
    internal ThrowingGameLauncherRun Run { get; }

    internal static ThrowingGameLauncherScene? Create(ThrowingGameCalibrationTrialSurface? surface,
        ThrowingGameLayout layout, ThrowingGameCalibrationPose calibration, ThrowingGameObjectZones zones,
        out ThrowingGameLauncherAvailability availability)
    {
        availability = ThrowingGameLauncherAvailability.NoSurface;
        if (surface is not { IsSide: false, Mesh: { TriangleCount: > 0 } mesh }) return null;
        availability = ThrowingGameLauncherAvailability.NoMarkers;
        if (ThrowingGameDirectedShotMarkers.Read(surface, layout) is not { } marks
            || (new Vector3D(marks.Goal.X - marks.Floor.X, 0, marks.Goal.Z - marks.Floor.Z)).LengthSquared < 1e-14)
            return null;
        availability = ThrowingGameLauncherAvailability.NoSupport;
        if (!mesh.TryGetHeight(marks.Floor.X, marks.Floor.Z, out var start)
            || !mesh.TryGetHeight(marks.Goal.X, marks.Goal.Z, out var goal)) return null;
        availability = ThrowingGameLauncherAvailability.StartOutside;
        var zone = zones.Zones.FirstOrDefault(item => item.Purpose == ThrowingGameZonePurpose.ShovelMovement);
        if (zone is null || BoundaryMargin(zone.Vertices, new(marks.Start.X, marks.Start.Y)) < -1e-8) return null;

        var sizes = SizesInMetres(surface, layout);
        var scale = surface.Metric ? 1 : sizes.ShovelLength / ThrowingGameTopObjectSizes.From(layout, mesh.SpanZ).ShovelLength;
        if (!double.IsFinite(scale) || scale <= 0) return null;
        var floor = new Point3D(marks.Floor.X, start, marks.Floor.Z);
        var target = new Point3D(marks.Goal.X, goal, marks.Goal.Z);
        availability = ThrowingGameLauncherAvailability.Ready;
        return new(mesh, marks with { Floor = floor, Goal = target }, zone, calibration, scale, sizes);
    }

    internal static ThrowingGameTopObjectSizes SizesInMetres(ThrowingGameCalibrationTrialSurface? surface, ThrowingGameLayout layout) =>
        surface is { IsSide: false, Metric: true }
            ? ThrowingGameTopObjectSizes.From(layout, surface.SpanV)
            : new(ThrowingGameLauncherAnimation.ShovelLength);

    internal Point3D FootAt(double distance)
    {
        var point = Source + _runVector * distance;
        point.Y = Mesh.TryGetHeight(point.X, point.Z, out var surface) ? surface : _startHeight;
        return SceneToWorld.Transform(point);
    }

    internal Point3D SceneZonePoint(ThrowingGameZonePoint point)
    {
        var x = (point.X - .5) * Mesh.SpanX;
        var z = (point.Z - .5) * Mesh.SpanZ;
        return new(x, Mesh.TryGetHeight(x, z, out var y) ? y : Mesh.MinHeight, z);
    }

    internal Point3D PlaceFoot(Point3D basePoint, Point3D foot)
    {
        var position = WorldToScene.Transform(foot);
        if (MarginAt(position) < _clearance)
        {
            var origin = WorldToScene.Transform(basePoint);
            var offset = position - origin;
            var inside = 0d;
            var outside = 1d;
            for (var iteration = 0; iteration < 9; iteration++)
            {
                var middle = (inside + outside) / 2;
                if (MarginAt(origin + offset * middle) >= _clearance) inside = middle;
                else outside = middle;
            }
            position = origin + offset * inside;
        }
        if (!Mesh.TryGetHeight(position.X, position.Z, out var y)) return basePoint;
        position.Y = y;
        return SceneToWorld.Transform(position);
    }

    private double FindRunDistance(double limit)
    {
        const double minimumStep = .001;
        var previous = 0d;
        var previousY = _startHeight;
        for (var step = 0; previous < limit && step < 16384; step++)
        {
            var raw = Source + _runVector * previous;
            var free = MarginAt(raw) - _clearance;
            if (free < minimumStep) break;
            // Distance to the nearest boundary is a safe upper bound on the next step, also for concave zones.
            var next = Math.Min(limit, previous + Math.Min(.025, free * .8));
            raw = Source + _runVector * next;
            if (!Mesh.TryGetHeight(raw.X, raw.Z, out var y)
                || Math.Abs(y - previousY) * Scale > Math.Max(.018, next - previous)) break;
            previous = next;
            previousY = y;
        }
        return previous;
    }

    private double MarginAt(Point3D point) => BoundaryMargin(_boundary, new(point.X * Scale, point.Z * Scale));

    internal static double BoundaryMargin(IReadOnlyList<ThrowingGameZonePoint> polygon, ThrowingGameZonePoint point)
    {
        var inside = false;
        var nearest = double.PositiveInfinity;
        for (var index = 0; index < polygon.Count; index++)
        {
            var a = polygon[index];
            var b = polygon[(index + 1) % polygon.Count];
            if ((a.Z > point.Z) != (b.Z > point.Z)
                && point.X < a.X + (b.X - a.X) * (point.Z - a.Z) / (b.Z - a.Z)) inside = !inside;
            var dx = b.X - a.X;
            var dz = b.Z - a.Z;
            var t = Math.Clamp(((point.X - a.X) * dx + (point.Z - a.Z) * dz) / (dx * dx + dz * dz), 0, 1);
            nearest = Math.Min(nearest, double.Hypot(point.X - a.X - t * dx, point.Z - a.Z - t * dz));
        }
        return inside ? nearest : -nearest;
    }
}
