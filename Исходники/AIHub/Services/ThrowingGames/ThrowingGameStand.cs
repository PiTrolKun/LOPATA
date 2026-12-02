using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameStand
{
    internal static ThrowingGameStandTrial Run(ThrowingGameLauncherScene scene, ThrowingGameProjectileSettings shovel,
        ThrowingGameLauncherSettings launcher, ThrowingGameRoundTargetSettings settings, ThrowingGameLauncherTrial? reference,
        ThrowingGameStandInstance[] parts, int? aimedPart, CancellationToken token)
    {
        var target = ThrowingGameRoundTarget.AtAuthoredAnchor(scene, -scene.Forward,
            scene.ShovelLength * settings.DiameterInShovels, settings.CenterSoftness, token);
        if (reference is not { Samples.Length: > 0 })
        {
            var animation = new ThrowingGameLauncherAnimation(scene.Run, scene.Forward, scene.FootAt,
                scene.PlaceFoot, modelScale: scene.ModelScale);
            reference = ThrowingGameLauncherFlight.Find(scene, new([]), animation, launcher, shovel, token);
        }

        var aimingPoint = aimedPart is { } index && index >= 0 && index < parts.Length
            ? PartGuide(scene.Start, scene.Forward, parts[index]) : target;
        var calculation = ThrowingGameLauncherFlight.AimAtRoundTarget(scene, reference, shovel, aimingPoint, token);
        var flight = ReferenceEquals(aimingPoint, target) ? calculation.Trial
            : ThrowingGameLauncherFlight.TestRoundTarget(scene, calculation.Trial, shovel, target, token);
        return ThrowingGameStandPhysics.Run(scene, target, flight, shovel, parts, settings.Points, token);
    }

    internal static ThrowingGameRoundTarget PartGuide(Point3D start, Vector3D forward, ThrowingGameStandInstance instance)
    {
        var unit = new Rect3D(-.5, -.5, -.5, 1, 1, 1);
        var primitive = instance.Part.Primitives.MaxBy(shape => shape.SizeX * shape.SizeY * shape.SizeZ)!;
        var transform = ThrowingGamePartSizing.Transform(primitive) * instance.Pose;
        var bounds = new MatrixTransform3D(transform).TransformBounds(unit);
        var center = bounds.Location + new Vector3D(bounds.SizeX, bounds.SizeY, bounds.SizeZ) * .5;
        var normal = start - center;
        normal.Y = 0;
        if (normal.LengthSquared < 1e-10) normal = -forward;
        normal.Normalize();
        var width = Math.Abs(normal.Z) * bounds.SizeX + Math.Abs(normal.X) * bounds.SizeZ;
        return new(center, normal, Math.Max(.01, Math.Min(bounds.SizeY, width)), 0);
    }
}
