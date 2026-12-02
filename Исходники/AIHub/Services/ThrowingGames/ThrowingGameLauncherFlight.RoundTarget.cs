using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameLauncherFlight
{
    private const int MinimumRoundTargetAngle = -60;
    private const int MaximumRoundTargetTrials = 240;

    internal static ThrowingGameRoundTargetPlacement? PlaceRoundTarget(ThrowingGameLauncherScene scene,
        ThrowingGameLauncherTrial reference, ThrowingGameProjectileSettings shovel, double diameter, double centerSoftness,
        CancellationToken token)
    {
        if (reference.Samples.Length == 0) return null;
        var target = ThrowingGameRoundTarget.AtAuthoredAnchor(scene, -scene.Forward, diameter, centerSoftness, token);
        return AimAtRoundTarget(scene, reference, shovel, target, token);
    }

    internal static ThrowingGameRoundTargetPlacement AimAtRoundTarget(ThrowingGameLauncherScene scene,
        ThrowingGameLauncherTrial reference, ThrowingGameProjectileSettings shovel, ThrowingGameRoundTarget target,
        CancellationToken token, double minimumAngle = MinimumRoundTargetAngle, double maximumAngle = MaxAngle)
    {
        var replay = TestRoundTarget(scene, reference, shovel, target, token);
        if (reference.Speed <= 0 || InRange(replay.Angle) && HitDistance(replay) <= target.Radius * .25)
            return Finish(replay, true);

        var animation = new ThrowingGameLauncherAnimation(scene.Run, scene.Forward, scene.FootAt,
            scene.PlaceFoot, modelScale: scene.ModelScale);
        const ThrowingGameLauncherPlayback mode = ThrowingGameLauncherPlayback.Combined;
        var time = animation.ReleaseTime(mode);
        var bearing = target.Center - animation.Sample(time, 0, mode).RightArm.End;
        bearing.Y = 0;
        if (bearing.LengthSquared < 1e-10) bearing = scene.Forward;
        bearing.Normalize();
        var evaluated = new Dictionary<(double Angle, double Speed), ThrowingGameLauncherTrial>();
        var geometry = new Dictionary<double, (Matrix3D Pose, double IdealSpeed, double GravityTerm)>();
        var best = InRange(replay.Angle) ? replay : Simulate(Math.Clamp(replay.Angle, minimumAngle, maximumAngle), replay.Speed, capture: false);
        Seed(reference.Angle);
        for (var angle = minimumAngle; angle <= maximumAngle && !OnCenter(); angle += 4) Seed(angle);

        // Keep different elevations available for refinement when a low line meets the terrain.
        var shortlist = evaluated.Values.OrderBy(Rank).DistinctBy(trial => Math.Floor(trial.Angle / 4)).Take(6).ToArray();
        foreach (var candidate in shortlist)
        {
            if (OnCenter()) break;
            foreach (var offset in new[] { 0d, -1, 1, -2, 2 })
            {
                var angle = candidate.Angle + offset;
                if (!InRange(angle)) continue;
                var tip = AtAngle(angle);
                var estimate = Evaluate(angle, tip.IdealSpeed);
                var close = Evaluate(angle, candidate.Speed);
                var refined = estimate is null || close is not null && Rank(close).CompareTo(Rank(estimate)) < 0 ? close : estimate;
                for (var attempt = 0; attempt < 2 && refined is { GoalHeightOffset: { } error }; attempt++)
                {
                    var drop = tip.GravityTerm / (refined.Speed * refined.Speed);
                    if (drop + error <= 1e-9) break;
                    refined = Evaluate(angle, refined.Speed * Math.Sqrt(drop / (drop + error)));
                }
                if (OnCenter()) break;
            }
        }

        if (ReferenceEquals(best, replay)) return Finish(replay, true);
        return Finish(Simulate(best.Angle, best.Speed, capture: true), false);

        ThrowingGameRoundTargetPlacement Finish(ThrowingGameLauncherTrial trial, bool replayed)
        {
            var boost = 1 + trial.Boost / 100;
            var force = trial.Speed * shovel.MassKg / (boost * ThrowingGameLauncherSettings.Gravity * ThrowingGameLauncherSettings.PushSeconds);
            return new(target, trial, replayed, Math.Clamp(force, 0, ThrowingGameLauncherSettings.MaximumForce));
        }

        double HitDistance(ThrowingGameLauncherTrial trial) =>
            trial.Result == ThrowingGameLauncherResult.Hit && trial.Contact is { } hit
                ? target.RadialDistance(hit.Point) : double.PositiveInfinity;

        (int Tier, double Distance, double Speed) Rank(ThrowingGameLauncherTrial trial) =>
            trial.Result == ThrowingGameLauncherResult.Hit ? (0, HitDistance(trial), trial.Speed) : (1, trial.Closest, trial.Speed);

        bool OnCenter() => HitDistance(best) <= target.Radius * .06;

        bool InRange(double angle) => angle >= minimumAngle && angle <= maximumAngle;

        void Seed(double angle)
        {
            if (!InRange(angle)) return;
            var speed = AtAngle(angle).IdealSpeed;
            Evaluate(angle, speed);
            Evaluate(angle, speed * .92);
            Evaluate(angle, speed * 1.08);
            Evaluate(angle, reference.Speed);
        }

        (Matrix3D Pose, double IdealSpeed, double GravityTerm) AtAngle(double angle)
        {
            if (geometry.TryGetValue(angle, out var cached)) return cached;
            var pose = animation.Sample(time, angle, mode, bearing).ShovelPose;
            var delta = target.Center - pose.Transform(new Point3D());
            var horizontal = Vector3D.DotProduct(delta, bearing);
            var radians = angle * Math.PI / 180;
            var cosine = Math.Cos(radians);
            var gravityTerm = ThrowingGameLauncherSettings.Gravity * horizontal * horizontal / (2 * cosine * cosine);
            var drop = horizontal * Math.Tan(radians) - delta.Y;
            // Ballistics supplies initial speeds only. Aerodynamics, spin and contact are evaluated by Trace.
            var speed = horizontal > 0 && drop > 1e-9 ? Math.Sqrt(gravityTerm / drop) : 0;
            var result = (pose, speed, gravityTerm);
            geometry.Add(angle, result);
            return result;
        }

        ThrowingGameLauncherTrial? Evaluate(double angle, double speed)
        {
            if (!double.IsFinite(speed) || speed <= 0) return null;
            speed = Math.Min(reference.Speed, Math.Round(speed, 6));
            if (evaluated.TryGetValue((angle, speed), out var prior)) return prior;
            if (evaluated.Count >= MaximumRoundTargetTrials) return null;
            var trial = Simulate(angle, speed, capture: false);
            evaluated.Add((angle, speed), trial);
            if (Rank(trial).CompareTo(Rank(best)) < 0) best = trial;
            return trial;
        }

        ThrowingGameLauncherTrial Simulate(double angle, double speed, bool capture) =>
            Trace(AtAngle(angle).Pose, bearing, angle, speed, reference.Boost, shovel, scene.ModelScale,
                scene, null, capture, token, roundTarget: target);
    }

    internal static ThrowingGameLauncherTrial ThrowAtAngle(ThrowingGameLauncherScene scene, ThrowingGameLauncherAnimation animation,
        ThrowingGameProjectileSettings shovel, ThrowingGameRoundTarget target, Vector3D heading, double elevation, double speed,
        CancellationToken token)
    {
        const ThrowingGameLauncherPlayback mode = ThrowingGameLauncherPlayback.Combined;
        var release = animation.Sample(animation.ReleaseTime(mode), elevation, mode, heading).ShovelPose;
        return Trace(release, heading, elevation, speed, 0, shovel, scene.ModelScale,
            scene, null, capture: true, token, roundTarget: target);
    }

    internal static ThrowingGameLauncherTrial TestRoundTarget(ThrowingGameLauncherScene scene,
        ThrowingGameLauncherTrial reference, ThrowingGameProjectileSettings shovel, ThrowingGameRoundTarget target,
        CancellationToken token)
    {
        if (reference.Samples.Length == 0) throw new ArgumentException("The reference throw has no release pose.", nameof(reference));
        return Trace(reference.Samples[0].Pose, reference.Heading, reference.Angle, reference.Speed, reference.Boost,
            shovel, scene.ModelScale, scene, null, capture: true, token, roundTarget: target);
    }
}
