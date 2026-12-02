using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal readonly record struct ThrowingGameDirectedShotMarkers(ThrowingGameImagePoint Start, ThrowingGameImagePoint Target,
    Point3D Floor, Point3D Goal)
{
    internal bool HasDepth => Floor.Z != 0 || Goal.Z != 0;

    internal static ThrowingGameDirectedShotMarkers? Read(ThrowingGameCalibrationTrialSurface surface, ThrowingGameLayout layout,
        ThrowingGameSideObjectPlacement? placement = null)
    {
        var sidePlacement = surface.IsSide && placement is { IsValid: true } ? placement : null;
        var start = sidePlacement?.Shovel ?? InCrop(layout.ShovelX, layout.ShovelY);
        var target = sidePlacement?.Enemy ?? InCrop(layout.EnemyX, layout.EnemyY);
        var shovelDepth = AtDepth(sidePlacement?.ShovelDepth ?? 0);
        var enemyDepth = AtDepth(sidePlacement?.EnemyDepth ?? 0);
        // The assembly already resolved optional grounding. Keep an authored shovel point at its saved height.
        var startResolved = sidePlacement?.Shovel is not null || shovelDepth != 0
            ? surface.TryAim(start.X, start.Y, out var floor)
            : surface.TryPick(start.X, start.Y, out floor);
        if (!startResolved
            || !surface.TryAim(target.X, target.Y, out var goal)) return null;
        if (surface.IsSide)
        {
            floor.Z = shovelDepth;
            goal.Z = enemyDepth;
        }
        if (start == target && floor.Z == goal.Z) return null;
        return new(start, target, floor, goal);

        ThrowingGameImagePoint InCrop(double u, double v) =>
            new((u - layout.ViewX) / layout.ViewWidth, (v - layout.ViewY) / layout.ViewHeight);

        double AtDepth(double fraction) => (surface.SideAssembly?.DepthInSceneWidths(fraction) ?? 0) * surface.SpanX;
    }

    internal ThrowingGameTrialLaunch? Launch(ThrowingGameCalibrationTrialSurface surface, double radius, double power,
        Vector3D offset, out Point3D aim, Vector3D? up = null)
    {
        if (surface.IsSide) offset.Z = 0;
        var launchUp = surface.IsSide ? new Vector3D(0, 1, 0) : up ?? new Vector3D(0, 1, 0);
        aim = Goal + new Vector3D(offset.X, 0, offset.Z) + offset.Y * launchUp;
        // Leave a muzzle gap proportional to the projectile so a low shot can travel before reaching the floor.
        var center = Floor + (2.25 * radius) * launchUp;
        if (power == 0) return new(Floor, center, new Vector3D(), radius);
        var heading = aim - center;
        if (heading.LengthSquared < 1e-14) return null;
        heading.Normalize();
        return new(Floor, center, heading * (power * 2 * Math.Sqrt(9.81 * surface.Scale)), radius);
    }
}
