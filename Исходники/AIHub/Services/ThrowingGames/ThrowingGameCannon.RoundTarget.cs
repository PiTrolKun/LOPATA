using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameCannon
{
    internal ThrowingGameCannonTargetTrial AimAtTarget(ThrowingGameCannonSettings settings, ThrowingGameProjectileSettings shovel,
        Point3D anchor, double diameter, double softness, CancellationToken token)
    {
        var (footing, target, heading) = CreateTarget(settings, anchor, diameter, softness);
        var shot = FindTargetShot(settings, shovel, target, heading, token);
        return new(footing, target, heading, shot, Fire(shot, shovel, token, target, heading));
    }

    internal (Point3D Anchor, ThrowingGameRoundTarget Target, Vector3D Heading) CreateTarget(ThrowingGameCannonSettings settings,
        Point3D anchor, double diameter, double softness)
    {
        var u = anchor.X / Surface.SpanX + .5;
        if (u >= Left && u <= Right) anchor.Y = Math.Max(anchor.Y, (.5 - _ground.At(u)) * Surface.SpanV);
        var heading = HeadingAt(settings, anchor);
        var target = new ThrowingGameRoundTarget(anchor + new Vector3D(0, diameter / 2 + .01 * diameter, 0),
            -heading, diameter, softness);
        return (anchor, target, heading);
    }

    internal Vector3D HeadingAt(ThrowingGameCannonSettings settings, Point3D aim)
    {
        var heading = aim - Foot(settings);
        heading.Y = 0;
        var forward = Facing(settings, 0);
        if (heading.LengthSquared < 1e-12 || Vector3D.DotProduct(heading, forward) < 0) heading = forward;
        heading.Normalize();
        return heading;
    }

    internal ThrowingGameCannonSettings FindTargetShot(ThrowingGameCannonSettings settings, ThrowingGameProjectileSettings shovel,
        ThrowingGameRoundTarget target, Vector3D heading, CancellationToken token, int minimumAngle = -15, int maximumAngle = 80)
    {
        var foot = Foot(settings);
        var tried = new HashSet<(double Angle, double Power)>();
        var candidates = new List<(ThrowingGameCannonSettings Shot, (int Hit, double Distance, double Power) Rank)>();
        Evaluate(Math.Clamp(settings.Angle, minimumAngle, maximumAngle), settings.Power);
        if (settings.Power > 0 && Vector3D.DotProduct(target.Center - foot, heading) > 0)
        {
            for (var angle = minimumAngle; angle <= maximumAngle && !OnCenter(); angle += 5) AtAngle(angle, settings.Power);
            var shortlist = candidates.OrderBy(candidate => candidate.Rank)
                .DistinctBy(candidate => Math.Floor(candidate.Shot.Angle / 5)).Take(4).ToArray();
            foreach (var candidate in shortlist)
                for (var offset = -2; offset <= 2 && !OnCenter(); offset++)
                    AtAngle(candidate.Shot.Angle + offset, candidate.Shot.Power);
        }

        return candidates.MinBy(candidate => candidate.Rank).Shot;

        bool OnCenter() => candidates.Any(candidate => candidate.Rank.Hit == 0 && candidate.Rank.Distance <= target.Radius * .08);

        void AtAngle(double angle, double power)
        {
            if (angle < minimumAngle || angle > maximumAngle) return;
            var radians = angle * Math.PI / 180;
            var axis = heading * Math.Cos(radians) + Vertical * Math.Sin(radians);
            var delta = target.Center - Muzzle(foot, axis);
            var distance = Vector3D.DotProduct(delta, heading);
            var drop = distance * Math.Tan(radians) - delta.Y;
            if (distance > 0 && drop > 0)
            {
                // Estimate the starting power. Every candidate is then tested with the shovel and scene collisions.
                var ideal = distance * Math.Sqrt(ThrowingGameLauncherSettings.Gravity / (2 * drop))
                    / (Math.Cos(radians) * Speed(100, shovel)) * 100;
                Evaluate(angle, ideal);
                Evaluate(angle, ideal * .90);
                Evaluate(angle, ideal * 1.10);
            }
            Evaluate(angle, power);
        }

        void Evaluate(double angle, double power)
        {
            token.ThrowIfCancellationRequested();
            if (!double.IsFinite(power)) return;
            power = Math.Min(settings.Power, Math.Round(power, 2));
            if (!tried.Add((angle, power))) return;
            var shot = settings with { Angle = angle, Power = power };
            var trial = Fire(shot, shovel, token, target, heading, capture: false);
            var rank = trial.TargetContact is { } hit ? (0, target.RadialDistance(hit.Point), power) : (1, trial.Closest, power);
            candidates.Add((shot, rank));
        }
    }
}

internal sealed record ThrowingGameCannonTargetTrial(Point3D Anchor, ThrowingGameRoundTarget Target, Vector3D Heading,
    ThrowingGameCannonSettings Shot, ThrowingGameCannonTrial Flight);
