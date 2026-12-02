using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameLauncherFlight
{
    private static readonly (Point3D Point, ThrowingGameProjectilePart Part)[] SideShovelProbes =
        [.. ThrowingGameProjectileGeometry.Hulls.SelectMany(hull => hull.Vertices()
            .Concat(hull.Edges().Select(edge => edge.Start + (edge.End - edge.Start) * .5))
            .Select(point => (point, hull.Part)))];

    internal static ThrowingGameCannonTrial TraceSideCannon(ThrowingGameCalibrationTrialSurface surface, Matrix3D release,
        Vector3D velocity, ThrowingGameProjectileSettings shovel, double modelScale, CancellationToken token,
        ThrowingGameRoundTarget? target = null, bool capture = true)
    {
        var body = new Body(release, velocity, shovel, modelScale);
        List<ThrowingGameLauncherSample>? trail = capture ? [new(0, release)] : null;
        var radius = Math.Max(1e-8, .012 * modelScale);
        var bodyRadius = Math.Max(radius, SideShovelProbes.Max(probe => (probe.Point - shovel.Center.ToPoint()).Length) * modelScale);
        var time = 0d;
        var closest = double.PositiveInfinity;
        for (var step = 0; time < 6 && step < 7_999; step++)
        {
            token.ThrowIfCancellationRequested();
            var pose = body.Pose;
            if (target is not null)
                closest = Math.Min(closest, Math.Min((target.Center - body.Center).Length, (target.Center - pose.Transform(new Point3D())).Length));
            foreach (var probe in SideShovelProbes)
            {
                var vertex = pose.Transform(probe.Point);
                if (surface.ContactWithSideDepth(vertex, radius) is { } contact)
                    return Finish(probe.Part, false) with { SurfaceContact = new(vertex, contact.Normal, probe.Part, false) };
            }
            if (target is not null && (target.Center - body.Center).LengthSquared <= Math.Pow(target.Diameter + bodyRadius, 2))
            {
                var inverse = pose;
                inverse.Invert();
                foreach (var prism in ThrowingGameLauncherPrism.Parts)
                    if (target.Hit(prism, pose, inverse, body.Velocity) is { } hit)
                    {
                        double? chance = null;
                        if (hit is { Part: ThrowingGameProjectilePart.Blade, Tip: true })
                        {
                            var tip = pose.Transform(BladeTipDirection);
                            tip.Normalize();
                            var deviation = Math.Acos(Math.Clamp(Vector3D.DotProduct(tip, -hit.Normal), -1, 1)) * 180 / Math.PI;
                            chance = shovel.PenetrationChance(deviation) * target.SoftnessAt(hit.Point);
                        }
                        return Finish(null, false, hit, chance);
                    }
            }
            if (surface.IsOutsideWithSideDepth(body.Center, bodyRadius)) return Finish(null, true);
            var dt = Math.Clamp(bodyRadius * .12 / Math.Max(.001, body.Velocity.Length), .001, 1d / 90);
            body.Advance(dt);
            time += dt;
            trail?.Add(new(time, body.Pose));
        }
        return Finish(null, false);

        ThrowingGameCannonTrial Finish(ThrowingGameProjectilePart? surfaceContact, bool exited,
            ThrowingGameLauncherContact? targetContact = null, double? embedChance = null) =>
            new(trail is null ? [] : [.. trail], surfaceContact, exited, targetContact, embedChance, closest);
    }
}
