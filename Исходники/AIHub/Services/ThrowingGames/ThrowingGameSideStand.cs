using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameSideStand
{
    internal const double MinimumFloorHalfDepthInWidths = .08;

    internal static (double Back, double Front) FloorDepth(ThrowingGameCalibrationTrialSurface surface)
    {
        var assembly = surface.SideAssembly!;
        return (-Math.Max(MinimumFloorHalfDepthInWidths, assembly.BackgroundDistance) * surface.SpanX,
            Math.Max(MinimumFloorHalfDepthInWidths, assembly.ForegroundDistance) * surface.SpanX);
    }

    internal static ThrowingGameStandTrial Run(ThrowingGameCannon scene, ThrowingGameCannonSettings setup,
        ThrowingGameProjectileSettings shovel, ThrowingGameRoundTarget target, int points,
        ThrowingGameStandInstance[] parts, int? aimedPart, CancellationToken token)
    {
        var aim = aimedPart is { } index && index >= 0 && index < parts.Length
            ? ThrowingGameStand.PartGuide(scene.Foot(setup), ThrowingGameCannon.Facing(setup, 0), parts[index])
            : target;
        var heading = scene.HeadingAt(setup, aim.Center);
        var shot = scene.FindTargetShot(setup, shovel, aim, heading, token);
        return Fire(scene, shot, shovel, target, points, parts, heading, token);
    }

    internal static ThrowingGameStandTrial Fire(ThrowingGameCannon scene, ThrowingGameCannonSettings shot,
        ThrowingGameProjectileSettings shovel, ThrowingGameRoundTarget target, int points,
        ThrowingGameStandInstance[] parts, Vector3D heading, CancellationToken token)
    {
        var flight = scene.Fire(shot, shovel, token, target, heading);
        var contact = flight.TargetContact ?? flight.SurfaceContact;
        var result = flight.TargetContact is not null ? ThrowingGameLauncherResult.Hit
            : flight.Contact is not null ? ThrowingGameLauncherResult.Obstacle
            : flight.Exited ? ThrowingGameLauncherResult.Exit : ThrowingGameLauncherResult.Miss;
        var center = shovel.Center.ToPoint();
        var from = flight.Samples[0].Pose.Transform(center);
        var to = contact?.Point ?? flight.Samples[^1].Pose.Transform(center);
        var remaining = contact is { } hit
            ? Math.Max(0, (hit.Part == ThrowingGameProjectilePart.Blade ? shovel.BladeDurability : shovel.HandleDurability) - shovel.ContactDamage)
            : 0;
        var trial = new ThrowingGameLauncherTrial(shot.Angle, heading, 0, scene.Speed(shot.Power, shovel),
            Math.Max(0, Vector3D.DotProduct(to - from, heading)), flight.Closest, flight.Duration, result,
            contact, remaining, flight.EmbedChance, flight.Samples);
        return ThrowingGameStandPhysics.RunSide(scene, target, trial, shovel, parts, points, token) with { CannonPower = shot.Power };
    }
}
