using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameLauncherResult { Hit, Short, Overshot, Obstacle, Miss, Exit }

internal readonly record struct ThrowingGameLauncherSample(double Time, Matrix3D Pose);

internal sealed record ThrowingGameLauncherTrial(double Angle, Vector3D Heading, double Boost, double Speed,
    double Range, double Closest, double Time, ThrowingGameLauncherResult Result, ThrowingGameLauncherContact? Contact,
    int Remaining, double? EmbedChance, ThrowingGameLauncherSample[] Samples)
{
    internal double? GoalHeightOffset { get; init; }
}

internal static partial class ThrowingGameLauncherFlight
{
    private static readonly Vector3D Up = new(0, 1, 0);
    private static readonly Vector3D BladeTipDirection = new(-.015, -.275, 0);
    private const double MaxAngle = 80;

    internal static ThrowingGameLauncherTrial Find(ThrowingGameLauncherScene scene, ThrowingGameLauncherTarget target,
        ThrowingGameLauncherAnimation animation, ThrowingGameLauncherSettings settings,
        ThrowingGameProjectileSettings shovel, CancellationToken token)
    {
        var mode = ThrowingGameLauncherPlayback.Combined;
        var time = animation.ReleaseTime(mode);
        var hand = animation.Sample(time, 0, mode).RightArm.End;
        var aim = AimPoint(scene);
        var bearing = aim - hand;
        bearing.Y = 0;
        if (bearing.LengthSquared < 1e-10) bearing = scene.Forward;
        bearing.Normalize();
        var boost = settings.BoostAt(scene.Run.SpeedAtRelease);
        var speed = settings.ReleaseSpeed(shovel.MassKg, boost);
        return FindByAngle(Simulate, speed);

        ThrowingGameLauncherTrial Simulate(double angle, bool capture)
        {
            var release = animation.Sample(time, angle, mode, bearing).ShovelPose;
            return Trace(release, bearing, angle, speed, boost, shovel, animation.ModelScale, scene, target, capture, token);
        }
    }

    private static ThrowingGameLauncherTrial FindByAngle(Func<double, bool, ThrowingGameLauncherTrial> simulate, double speed)
    {
        var evaluated = new Dictionary<double, ThrowingGameLauncherTrial>();
        Evaluate(0);
        if (speed > 0)
        {
            for (var angle = 4; angle <= MaxAngle; angle += 4) Evaluate(angle);
            if (!evaluated.Values.Any(result => result.Result == ThrowingGameLauncherResult.Hit))
                for (var angle = 1; angle < MaxAngle; angle++) Evaluate(angle);
            var candidates = evaluated.Values.OrderBy(Rank).ThenBy(result => result.Closest).Take(4).ToArray();
            foreach (var candidate in candidates)
                for (var offset = -2; offset <= 2; offset++) Evaluate(candidate.Angle + offset * .5);
        }
        var best = evaluated.Values.OrderBy(Rank).ThenBy(result => result.Closest).ThenBy(result => result.Time).First();
        return simulate(best.Angle, true);

        void Evaluate(double angle)
        {
            if (angle >= 0 && angle <= MaxAngle && !evaluated.ContainsKey(angle))
                evaluated.Add(angle, simulate(angle, false));
        }

        static int Rank(ThrowingGameLauncherTrial result) => result.Result == ThrowingGameLauncherResult.Hit ? 0 : 1;
    }

    internal static ThrowingGameLauncherTrial Preview(ThrowingGameLauncherAnimation animation, ThrowingGameLauncherPlayback mode,
        ThrowingGameLauncherSettings settings, ThrowingGameProjectileSettings shovel, double boost)
    {
        const double angle = 23;
        var heading = new Vector3D(0, 0, 1);
        var release = animation.Sample(animation.ReleaseTime(mode), angle, mode, heading).ShovelPose;
        return Trace(release, heading, angle, settings.ReleaseSpeed(shovel.MassKg, boost), boost, shovel, animation.ModelScale,
            null, null, capture: true, CancellationToken.None);
    }

    private static Point3D AimPoint(ThrowingGameLauncherScene scene) => scene.Target + Up * (scene.TargetHeight * .60);

    private static ThrowingGameLauncherTrial Trace(Matrix3D release, Vector3D heading, double angle, double speed,
        double boost, ThrowingGameProjectileSettings shovel, double modelScale, ThrowingGameLauncherScene? scene,
        ThrowingGameLauncherTarget? target, bool capture, CancellationToken token, ThrowingGameRoundTarget? roundTarget = null)
    {
        var body = new Body(release, ThrowingGameLauncherAnimation.Aim(heading, angle) * speed, shovel, modelScale);
        var start = body.Center;
        var samples = capture ? new List<ThrowingGameLauncherSample> { new(0, release) } : null;
        var aim = roundTarget?.Center ?? (scene is null ? new Point3D() : AimPoint(scene));
        var closest = (aim - body.Center).Length;
        var previousTip = release.Transform(new Point3D());
        var previousGoalDepth = roundTarget?.DepthFromFace(previousTip) ?? 0;
        double? goalHeightOffset = null;
        var maximumTravel = Math.Clamp(.019 * modelScale, .0025, .019);
        var elapsed = 0d;
        var nextFrame = 1d / 60;
        var result = ThrowingGameLauncherResult.Exit;
        ThrowingGameLauncherContact? impact = null;
        while (elapsed < 8)
        {
            token.ThrowIfCancellationRequested();
            // Bound spatial motion as well as time to avoid skipping a surface on fast throws.
            var dt = Math.Min(ThrowingGameProjectileTrial.StepSeconds, maximumTravel / Math.Max(1, body.Velocity.Length));
            body.Advance(dt);
            elapsed += dt;
            var pose = body.Pose;
            if (samples is not null && elapsed >= nextFrame)
            {
                samples.Add(new(elapsed, pose));
                nextFrame += 1d / 60;
            }
            closest = Math.Min(closest, (aim - body.Center).Length);
            if (roundTarget is not null)
            {
                var bladePoint = pose.Transform(new Point3D());
                closest = Math.Min(closest, (aim - bladePoint).Length);
                var depth = roundTarget.DepthFromFace(bladePoint);
                if (goalHeightOffset is null && previousGoalDepth > 0 && depth <= 0)
                    goalHeightOffset = previousTip.Y + previousGoalDepth / (previousGoalDepth - depth) * (bladePoint.Y - previousTip.Y) - aim.Y;
                previousTip = bladePoint;
                previousGoalDepth = depth;
            }

            if (scene is null)
            {
                if (body.Center.Y < -.01 || (body.Center - start).Length > 3.2) break;
                continue;
            }

            var localToScene = pose * scene.WorldToScene;
            var inverse = pose;
            inverse.Invert();
            var sceneToLocal = scene.SceneToWorld * inverse;
            ThrowingGameLauncherContact? obstacle = null;
            foreach (var prism in ThrowingGameLauncherPrism.Parts)
            {
                if (obstacle is null && scene.Mesh.HitLauncherPrism(prism, localToScene, sceneToLocal) is { } ground)
                {
                    var normal = scene.SceneToWorld.Transform(ground.Normal);
                    normal.Normalize();
                    obstacle = ground with { Point = scene.SceneToWorld.Transform(ground.Point), Normal = normal };
                }
                impact ??= roundTarget?.Hit(prism, pose, inverse, body.Velocity) ?? target?.Hit(prism, pose, inverse);
            }

            if (obstacle is { } surface && (roundTarget is not null || impact is null
                || Vector3D.DotProduct(surface.Point - impact.Value.Point, heading) < 0))
            {
                impact = surface;
                var ahead = Vector3D.DotProduct(surface.Point - (roundTarget?.Center ?? scene.Target), heading);
                var elevated = surface.Point.Y - Math.Max(scene.Start.Y, scene.Target.Y) > .14 * modelScale;
                var targetTolerance = .10 * modelScale;
                result = surface.Normal.Y < .70 || (ahead < -.12 * modelScale && elevated) ? ThrowingGameLauncherResult.Obstacle
                    : ahead < -targetTolerance ? ThrowingGameLauncherResult.Short
                    : ahead > targetTolerance ? ThrowingGameLauncherResult.Overshot : ThrowingGameLauncherResult.Miss;
                break;
            }
            if (impact is not null)
            {
                result = ThrowingGameLauncherResult.Hit;
                closest = 0;
                break;
            }

            var raw = scene.WorldToScene.Transform(body.Center);
            var radius = scene.ShovelLength / scene.Scale;
            if (Math.Abs(raw.X) > scene.Mesh.SpanX / 2 + radius || Math.Abs(raw.Z) > scene.Mesh.SpanZ / 2 + radius
                || raw.Y < scene.Mesh.MinHeight - radius) break;
        }

        samples?.Add(new(elapsed, body.Pose));
        var finish = impact?.Point ?? body.Center;
        var range = Math.Max(0, Vector3D.DotProduct(finish - start, heading));
        var remaining = impact is { } hit ? Math.Max(0, (hit.Part == ThrowingGameProjectilePart.Blade
            ? shovel.BladeDurability : shovel.HandleDurability) - shovel.ContactDamage) : 0;
        double? chance = null;
        if (impact is { Part: ThrowingGameProjectilePart.Blade, Tip: true } tip)
        {
            var direction = body.Pose.Transform(BladeTipDirection);
            direction.Normalize();
            var deviation = Math.Acos(Math.Clamp(Vector3D.DotProduct(direction, -tip.Normal), -1, 1)) * 180 / Math.PI;
            chance = shovel.PenetrationChance(deviation);
            if (roundTarget is not null && result == ThrowingGameLauncherResult.Hit)
                chance *= roundTarget.SoftnessAt(tip.Point);
        }
        return new(angle, heading, boost, speed, range, closest, elapsed, result, impact, remaining, chance,
            samples is null ? [] : [.. samples]) { GoalHeightOffset = goalHeightOffset };
    }

    private sealed class Body
    {
        private readonly Point3D _center;
        private readonly double _mass;
        private readonly double _modelScale;
        private readonly Matrix3D _inverseInertia;
        private Vector3D _momentum;
        private Matrix3D _rotation;

        internal Body(Matrix3D release, Vector3D velocity, ThrowingGameProjectileSettings settings, double modelScale)
        {
            _center = settings.Center.ToPoint();
            _mass = settings.MassKg;
            _modelScale = modelScale;
            var inverseScale = 1 / modelScale;
            var inverseScaleSquared = inverseScale * inverseScale;
            var inertia = ThrowingGameProjectileMassDistribution.Create(1, _center).Inertia;
            inertia.Invert();
            inertia.Scale(new(inverseScaleSquared, inverseScaleSquared, inverseScaleSquared));
            _inverseInertia = inertia;
            Center = release.Transform(_center);
            _rotation = release;
            _rotation.OffsetX = _rotation.OffsetY = _rotation.OffsetZ = 0;
            _rotation.Scale(new(inverseScale, inverseScale, inverseScale));
            Velocity = velocity;
        }

        internal Point3D Center { get; private set; }
        internal Vector3D Velocity { get; private set; }
        internal Matrix3D Pose
        {
            get
            {
                var pose = _rotation;
                // The models, hulls and saved center share canonical local coordinates.
                pose.Scale(new(_modelScale, _modelScale, _modelScale));
                pose.Translate(Center - pose.Transform(_center));
                return pose;
            }
        }

        internal void Advance(double time)
        {
            var inverse = _rotation;
            inverse.Invert();
            var localVelocity = inverse.Transform(Velocity);
            var localMomentum = inverse.Transform(_momentum);
            ThrowingGameProjectileAir.Apply(time, _mass, _center, _inverseInertia, ref localVelocity, ref localMomentum, _modelScale);
            Velocity = _rotation.Transform(localVelocity) - Up * (ThrowingGameLauncherSettings.Gravity * time);
            _momentum = _rotation.Transform(localMomentum);
            Center += Velocity * time;
            var spin = _rotation.Transform(_inverseInertia.Transform(localMomentum)) / _mass;
            var length = spin.Length;
            if (length > 1e-8) _rotation.Rotate(new Quaternion(spin / length, length * time * 180 / Math.PI));
        }
    }
}
