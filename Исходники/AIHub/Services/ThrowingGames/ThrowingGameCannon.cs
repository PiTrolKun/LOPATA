using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameCannonStyle { BlackClassic, Gold }

internal sealed record ThrowingGameCannonSettings(double X, double Depth = 0, double Angle = 30, double Power = 60,
    bool FacesLeft = false, ThrowingGameCannonStyle Style = ThrowingGameCannonStyle.BlackClassic)
{
    internal bool IsValid => X is >= 0 and <= 1 && Depth is >= -1 and <= 1 && Angle is >= -15 and <= 80
        && Power is >= 0 and <= 100 && Enum.IsDefined(Style);
}

internal sealed partial class ThrowingGameCannon(ThrowingGameCalibrationTrialSurface surface, ThrowingGameSideGround ground, double shovelSize)
{
    private static readonly Vector3D Vertical = new(0, 1, 0);
    private static readonly Vector3D RollAxis = new(0, 0, 1);
    private static readonly Vector3D InsertionAxis = WoodAxis();
    private static readonly Point3D WoodSeat = WoodMuzzle();
    private static readonly double WoodLength = WoodDistance();
    private readonly ThrowingGameSideGround _ground = ground;

    internal ThrowingGameCalibrationTrialSurface Surface { get; } = surface;
    internal double Left => Math.Min(_ground.X1, _ground.X2);
    internal double Right => Math.Max(_ground.X1, _ground.X2);
    internal double ModelScale => shovelSize / ThrowingGameLauncherAnimation.ShovelLength;
    internal double BarrelLength => WoodLength * ModelScale;
    internal double ShovelLength => shovelSize;
    internal double BaseHeight => Math.Max(.25 * shovelSize, .14 * BarrelLength);

    internal Point3D Foot(ThrowingGameCannonSettings settings, double recoil = 0)
    {
        var u = Math.Clamp(settings.X + recoil * (settings.FacesLeft ? 1 : -1) / Surface.SpanX, Left, Right);
        var z = Surface.SideAssembly!.DepthInSceneWidths(settings.Depth) * Surface.SpanX;
        return new((u - .5) * Surface.SpanX, (.5 - _ground.At(u)) * Surface.SpanV, z);
    }

    internal static Vector3D Facing(ThrowingGameCannonSettings settings, double angle)
    {
        var radians = angle * Math.PI / 180;
        return new((settings.FacesLeft ? -1 : 1) * Math.Cos(radians), Math.Sin(radians), 0);
    }

    internal static Quaternion AimRotation(ThrowingGameCannonSettings settings, Vector3D? heading)
    {
        if (heading is not { } direction) return Quaternion.Identity;
        var azimuth = Math.Atan2(-direction.Z, direction.X) * 180 / Math.PI;
        return new(Vertical, azimuth - (settings.FacesLeft ? 180 : 0));
    }

    internal Point3D Muzzle(Point3D foot, Vector3D axis) => foot + Vertical * BaseHeight + axis * BarrelLength;

    internal Matrix3D LoadedShovel(Point3D muzzle, Vector3D axis, Quaternion? bearing = null)
    {
        var turn = Math.Atan2(axis.Y, axis.X) - Math.Atan2(InsertionAxis.Y, InsertionAxis.X);
        var pose = Matrix3D.Identity;
        pose.Scale(new(ModelScale, ModelScale, ModelScale));
        pose.Rotate(new Quaternion(RollAxis, turn * 180 / Math.PI));
        if (bearing is { } yaw) pose.Rotate(yaw);
        pose.Translate(muzzle - pose.Transform(WoodSeat));
        return pose;
    }

    internal ThrowingGameCannonTrial Fire(ThrowingGameCannonSettings settings, ThrowingGameProjectileSettings shovel,
        CancellationToken token, ThrowingGameRoundTarget? target = null, Vector3D? heading = null, bool capture = true)
    {
        var axis = Facing(settings, settings.Angle);
        var bearing = AimRotation(settings, heading);
        var yaw = Matrix3D.Identity;
        yaw.Rotate(bearing);
        var direction = yaw.Transform(axis);
        var release = LoadedShovel(Muzzle(Foot(settings), direction), axis, bearing);
        return ThrowingGameLauncherFlight.TraceSideCannon(Surface, release, direction * Speed(settings.Power, shovel),
            shovel, ModelScale, token, target, capture);
    }

    internal double Speed(double power, ThrowingGameProjectileSettings shovel) =>
        power / 100 * 2 * Math.Sqrt(ThrowingGameLauncherSettings.Gravity * Surface.Scale)
        * Math.Sqrt(new ThrowingGameProjectileSettings().MassKg / shovel.MassKg);

    internal static double RecoilAt(double seconds)
    {
        if (seconds <= 0 || seconds >= .42) return 0;
        var recovery = Math.Clamp((seconds - .075) / .345, 0, 1);
        return seconds < .075 ? 1 - Math.Pow(1 - seconds / .075, 2)
            : 1 - recovery * recovery * (3 - 2 * recovery);
    }

    internal static double BarrelAngleAt(double aimed, double seconds)
    {
        var drop = Math.Clamp((seconds - .10) / .42, 0, 1);
        return aimed * (1 - drop * drop * (3 - 2 * drop));
    }

    private static Vector3D WoodAxis()
    {
        var outline = ThrowingGameProjectileGeometry.Shaft.Outline;
        var forward = (outline[0] + (outline[1] - outline[0]) * .5)
            - (outline[2] + (outline[3] - outline[2]) * .5);
        forward.Normalize();
        return new(forward.X, forward.Y, 0);
    }

    private static Point3D WoodMuzzle()
    {
        var shaft = ThrowingGameProjectileGeometry.Shaft.Outline;
        var near = shaft[0] + (shaft[1] - shaft[0]) * .5;
        var seat = new Point3D(near.X, near.Y, 0);
        var metalShoulder = ThrowingGameProjectileGeometry.Blade.Vertices().Min(Project);
        return seat + InsertionAxis * (metalShoulder - Project(seat));
    }

    private static double WoodDistance()
    {
        var positions = WoodPoints().Select(Project).ToArray();
        return positions.Max() - positions.Min();
    }

    private static IEnumerable<Point3D> WoodPoints() => ThrowingGameProjectileGeometry.Hulls
        .Where(hull => hull.Part == ThrowingGameProjectilePart.Handle).SelectMany(hull => hull.Vertices());

    private static double Project(Point3D point) => Vector3D.DotProduct((Vector3D)point, InsertionAxis);
}

internal sealed record ThrowingGameCannonTrial(ThrowingGameLauncherSample[] Samples, ThrowingGameProjectilePart? Contact, bool Exited,
    ThrowingGameLauncherContact? TargetContact, double? EmbedChance, double Closest)
{
    internal ThrowingGameLauncherContact? SurfaceContact { get; init; }
    internal double Duration => Samples[^1].Time;
}
