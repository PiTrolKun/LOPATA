using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameAimStep { Elevation, Direction, Effort }

internal readonly record struct ThrowingGameAim(double Elevation, double Direction, double Effort)
{
    internal Vector3D Heading(Vector3D center)
    {
        var rotation = Matrix3D.Identity;
        rotation.Rotate(new Quaternion(new Vector3D(0, 1, 0), Direction));
        return rotation.Transform(center);
    }

    internal double ScaleEffort(double reference) => reference * Effort / 53;
}

internal sealed class ThrowingGameAimCursor(Random random)
{
    private double _duration = .1 + .9 * random.NextDouble();
    private double _start;

    internal double Position(double elapsed)
    {
        while (elapsed >= _start + _duration)
        {
            _start += _duration;
            _duration = .1 + .9 * random.NextDouble();
        }
        return 1 - Math.Abs(2 * (elapsed - _start) / _duration - 1);
    }
}

internal sealed class ThrowingGamePlay(ThrowingGameProjectileSettings initialShovel)
{
    internal const double StageSeconds = 6;
    private const double MinimumResultDelay = 6;
    internal ThrowingGameProjectileSettings Shovel { get; private set; } = initialShovel;
    internal bool Broken => Shovel.BladeDurability == 0 || Shovel.HandleDurability == 0;
    internal long Score { get; private set; }

    internal static (ThrowingGameCameraTimeline Timeline, double ResultTime) ReplayTiming(
        double releaseTime, double flightTime, double lastActionTime, int speedPercent)
    {
        var timeline = new ThrowingGameCameraTimeline(releaseTime, flightTime, speedPercent / 100d);
        var afterLanding = lastActionTime - flightTime;
        var resultTime = Math.Max(releaseTime + MinimumResultDelay, timeline.LandingTime + afterLanding);
        return (timeline, resultTime);
    }

    internal int Finish(ThrowingGameStandTrial trial)
    {
        if (trial.Flight.Contact is { } contact)
            Shovel = contact.Part == ThrowingGameProjectilePart.Blade
                ? Shovel with { BladeDurability = trial.Flight.Remaining }
                : Shovel with { HandleDurability = trial.Flight.Remaining };

        var points = trial.Hit switch
        {
            ThrowingGameStandHit.Direct => 10,
            ThrowingGameStandHit.Chain when trial.ParticipatingParts == 1 => 100,
            ThrowingGameStandHit.Chain => 200 * trial.ParticipatingParts,
            _ => 0
        };
        Score += points;
        return points;
    }
}

internal readonly record struct ThrowingGamePlayReference(Vector3D Heading, double Effort, double Elevation, bool Hit);

internal sealed record ThrowingGamePlayField(
    Func<CancellationToken, ThrowingGamePlayReference> Prepare,
    Func<ThrowingGamePlayReference, ThrowingGameAim, ThrowingGameProjectileSettings, CancellationToken, ThrowingGameStandTrial> Fire)
{
    internal static ThrowingGamePlayField Top(ThrowingGameLauncherScene scene, ThrowingGameLauncherAnimation animation,
        ThrowingGameProjectileSettings shovel, ThrowingGameLauncherSettings launcher, ThrowingGameRoundTargetSettings settings,
        ThrowingGameLauncherTrial? standReference, ThrowingGameStandInstance[] parts)
    {
        ThrowingGameRoundTarget? target = null;
        return new(Prepare, Fire);

        ThrowingGamePlayReference Prepare(CancellationToken token)
        {
            var center = target = ThrowingGameRoundTarget.AtAuthoredAnchor(scene, -scene.Forward,
                scene.ShovelLength * settings.DiameterInShovels, settings.CenterSoftness, token);
            var initial = standReference is { Samples.Length: > 0 } ? standReference
                : ThrowingGameLauncherFlight.Find(scene, new([]), animation, launcher, shovel, token);
            var trial = ThrowingGameLauncherFlight.AimAtRoundTarget(scene, initial, shovel, center, token, 0, 90).Trial;
            var actual = ThrowingGameStandPhysics.Run(scene, center, trial, shovel, parts, settings.Points, token);
            return new(trial.Heading, trial.Speed, trial.Angle, actual.Hit != ThrowingGameStandHit.None);
        }

        ThrowingGameStandTrial Fire(ThrowingGamePlayReference reference, ThrowingGameAim aim,
            ThrowingGameProjectileSettings current, CancellationToken token)
        {
            var flight = ThrowingGameLauncherFlight.ThrowAtAngle(scene, animation, current, target!,
                aim.Heading(reference.Heading), aim.Elevation, aim.ScaleEffort(reference.Effort), token);
            return ThrowingGameStandPhysics.Run(scene, target!, flight, current, parts, settings.Points, token);
        }
    }

    internal static ThrowingGamePlayField Side(ThrowingGameCannon scene, ThrowingGameCannonSettings setup,
        ThrowingGameProjectileSettings shovel, ThrowingGameRoundTarget target, int points, ThrowingGameStandInstance[] parts)
    {
        var heading = scene.HeadingAt(setup, target.Center);
        return new(Prepare, Fire);

        ThrowingGamePlayReference Prepare(CancellationToken token)
        {
            var shot = scene.FindTargetShot(setup, shovel, target, heading, token, 0, 90);
            var actual = ThrowingGameSideStand.Fire(scene, shot, shovel, target, points, parts, heading, token);
            return new(heading, shot.Power, shot.Angle, actual.Hit != ThrowingGameStandHit.None);
        }

        ThrowingGameStandTrial Fire(ThrowingGamePlayReference reference, ThrowingGameAim aim,
            ThrowingGameProjectileSettings current, CancellationToken token) =>
            ThrowingGameSideStand.Fire(scene, setup with { Angle = aim.Elevation, Power = aim.ScaleEffort(reference.Effort) },
                current, target, points, parts, reference.Heading, token);
    }
}
