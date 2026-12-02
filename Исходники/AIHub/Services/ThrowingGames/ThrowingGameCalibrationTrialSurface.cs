using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationTrialSurface
{
    private readonly ThrowingGameCollisionMesh? _mesh;
    private readonly ThrowingGameSideCollisionData? _side;
    private readonly bool _hasSideObstacles;

    private ThrowingGameCalibrationTrialSurface(ThrowingGameCollisionMesh? mesh, ThrowingGameSideCollisionData? side,
        double spanX, double spanV, bool metric, ThrowingGameSideSceneAssembly? sideAssembly = null)
    {
        _mesh = mesh;
        _side = side;
        SpanX = spanX;
        SpanV = spanV;
        Metric = metric;
        SideAssembly = sideAssembly;
        _hasSideObstacles = side is not null && Array.IndexOf(side.Middle, (byte)1) >= 0;
        HasSurface = mesh is { TriangleCount: > 0 } || _hasSideObstacles || sideAssembly?.Ground is not null;
    }

    internal double SpanX { get; }
    internal double SpanV { get; }
    internal double Scale => Math.Min(SpanX, SpanV);
    internal bool Metric { get; }
    internal bool IsSide => _side is not null;
    internal ThrowingGameCollisionMesh? Mesh => _mesh;
    internal ThrowingGameSideSceneAssembly? SideAssembly { get; }
    internal double SideForegroundZ => (SideAssembly?.ForegroundDistance ?? 0) * SpanX;
    private double SideBackgroundZ => -(SideAssembly?.BackgroundDistance ?? 0) * SpanX;
    internal bool HasSurface { get; }

    internal bool HasSameGeometry(ThrowingGameCalibrationTrialSurface other)
    {
        if (SpanX != other.SpanX || SpanV != other.SpanV || Metric != other.Metric
            || !ReferenceEquals(_mesh, other._mesh)) return false;
        if (_side is not { } side) return other._side is null;
        if (other._side is not { } otherSide || side.Width != otherSide.Width || side.Height != otherSide.Height
            || !side.Middle.AsSpan().SequenceEqual(otherSide.Middle)) return false;
        if (SideAssembly is not { } assembly) return other.SideAssembly is null;
        return other.SideAssembly is { } otherAssembly && assembly.Ground == otherAssembly.Ground
            && assembly.Data.Settings.CloseFloorEdges == otherAssembly.Data.Settings.CloseFloorEdges
            && assembly.ForegroundDistance == otherAssembly.ForegroundDistance
            && assembly.BackgroundDistance == otherAssembly.BackgroundDistance
            && assembly.Owners.AsSpan().SequenceEqual(otherAssembly.Owners);
    }

    internal static ThrowingGameCalibrationTrialSurface Top(ThrowingGameCollisionMesh mesh, bool metric = false) =>
        new(mesh, null, mesh.SpanX, mesh.SpanZ, metric);

    internal static ThrowingGameCalibrationTrialSurface Side(ThrowingGameSideCollisionData data,
        double spanX, double spanY, bool metric = false, ThrowingGameSideSceneAssembly? assembly = null)
    {
        var pixelCount = data.Width * data.Height;
        if (!(spanX > 0 && double.IsFinite(spanX) && spanY > 0 && double.IsFinite(spanY))
            || !ThrowingGameSideCollisionData.ValidSize(data.Width, data.Height)
            || data.Middle?.Length != pixelCount)
            throw new ArgumentException("ThrowingGames.Collision.InvalidData");

        if (assembly is not null)
        {
            if (assembly.Data.Width != data.Width || assembly.Data.Height != data.Height
                || assembly.Owners.Length != pixelCount || assembly.Obstacles.Length != pixelCount
                || assembly.Ground is { IsValid: false })
                throw new ArgumentException("ThrowingGames.Collision.InvalidData");
            data = data with { Middle = assembly.Obstacles };
        }

        return new(null, data, spanX, spanY, metric, assembly);
    }

    internal bool TryPick(double u, double v, out Point3D point)
    {
        if (!TryAim(u, v, out point)) return false;
        if (_side is { } data && SideSupport(data, u, v) is { } support)
            point.Y = (.5 - support) * SpanV;
        return true;
    }

    internal bool TryAim(double u, double v, out Point3D point)
    {
        point = default;
        if (u is not (>= 0 and <= 1) || v is not (>= 0 and <= 1)) return false;

        var x = (u - .5) * SpanX;
        if (_mesh is { } mesh)
        {
            var z = (v - .5) * SpanV;
            // A click above a void still gives the drop a launch reference. The contact mesh keeps the void.
            point = new(x, mesh.TryGetHeight(x, z, out var height) ? height : mesh.MinHeight, z);
        }
        else
        {
            point = new(x, (.5 - v) * SpanV, 0);
        }

        return true;
    }

    internal bool TryGetTopGround(double x, double z, out double height)
    {
        height = default;
        return _mesh is not null && _mesh.TryGetHeight(x, z, out height);
    }

    internal bool IsOutside(Point3D center, double radius) => _mesh is { } mesh
        ? Math.Abs(center.X) > SpanX / 2 + radius || Math.Abs(center.Z) > SpanV / 2 + radius
            || center.Y + radius < mesh.MinHeight
        : SideOutsideScene(center, radius);

    internal bool IsOutsideWithSideDepth(Point3D center, double radius) => IsOutside(center, radius)
        || center.Z + radius < SideBackgroundZ || center.Z - radius > SideForegroundZ;

    internal ThrowingGameTrialContact? Contact(Point3D center, double radius) => Contact(center, radius, false);

    internal ThrowingGameTrialContact? ContactWithSideDepth(Point3D center, double radius) => Contact(center, radius, true);

    private ThrowingGameTrialContact? Contact(Point3D center, double radius, bool useSideDepth)
    {
        if (!HasSurface || !double.IsFinite(center.X) || !double.IsFinite(center.Y) || !double.IsFinite(center.Z)
            || !double.IsFinite(radius) || radius <= 0) return null;
        if (_mesh is { } mesh) return mesh.TrialContact(center, radius);
        var obstacle = _hasSideObstacles ? SideContact(_side!, center, radius, useSideDepth) : null;
        var ribbonOffset = useSideDepth ? center.Z - Math.Clamp(center.Z, SideBackgroundZ, SideForegroundZ) : 0;
        if (Math.Abs(ribbonOffset) >= radius) return obstacle;
        var ground = SideRibbonContact(SideGroundContact(center, radius), radius, ribbonOffset, ground: true);
        if (ground is { } support && (obstacle is null || support.Depth > obstacle.Value.Depth))
            obstacle = support;
        var wall = SideRibbonContact(SideWallContact(center, radius), radius, ribbonOffset, ground: false);
        return wall is { } edge && (obstacle is null || edge.Depth > obstacle.Value.Depth) ? edge : obstacle;
    }
}
