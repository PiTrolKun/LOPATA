using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameStandPhysics
{
    private static readonly Vector3D Up = new(0, 1, 0);
    private static readonly Vector3D BladeTipDirection = new(-.015, -.275, 0);
    private const double GroundClearance = .002;
    private const double SimulationSeconds = 3;
    private const double StepSeconds = 1d / 120;
    private const double FrameSeconds = 1d / 60;
    private const int MaximumSteps = 3_600;

    internal static ThrowingGameStandInstance? TryPlace(ThrowingGameLauncherScene scene,
        ThrowingGameStandPart placement, ThrowingGamePart part)
    {
        if (!(placement.U is >= 0 and <= 1 && placement.V is >= 0 and <= 1 && double.IsFinite(placement.Yaw)))
            return null;
        var x = (placement.U - .5) * scene.Mesh.SpanX;
        var z = (placement.V - .5) * scene.Mesh.SpanZ;
        if (!scene.Mesh.TryGetHeight(x, z, out var y)) return null;
        var footing = scene.SceneToWorld.Transform(new Point3D(x, y, z));
        return PlaceAt(placement, part, footing, shapes => GroundContact(scene, shapes, GroundClearance));
    }

    private static ThrowingGameStandInstance PlaceAt(ThrowingGameStandPart placement, ThrowingGamePart part,
        Point3D footing, Func<IEnumerable<Collider>, Contact?> supportContact)
    {
        var hulls = MakePartHulls(part);
        var pose = Matrix3D.Identity;
        pose.Rotate(new Quaternion(Up, placement.Yaw));
        var bounds = Rect3D.Empty;
        foreach (var hull in hulls)
            foreach (var vertex in hull.Vertices)
                bounds.Union(pose.Transform(vertex));
        var center = CenterOf(bounds);
        pose.Translate(new(footing.X - center.X, footing.Y - bounds.Y + GroundClearance, footing.Z - center.Z));
        for (var pass = 0; pass < 7; pass++)
        {
            if (supportContact(hulls.Select(hull => hull.At(pose))) is not { } contact) break;
            pose.Translate(Up * contact.Depth);
        }
        return new(placement, part, pose);
    }

    internal static ThrowingGameStandTrial Run(ThrowingGameLauncherScene scene, ThrowingGameRoundTarget target,
        ThrowingGameLauncherTrial flight, ThrowingGameProjectileSettings shovel,
        ThrowingGameStandInstance[] instances, int points, CancellationToken token) =>
        Simulate(scene.ShovelLength, target, flight, shovel, instances, points, body =>
        {
            if (GroundContact(scene, body.Colliders, 0) is { } ground) SettleOnGround(body, ground);
        }, token);

    private static ThrowingGameStandTrial Simulate(double shovelLength, ThrowingGameRoundTarget target,
        ThrowingGameLauncherTrial flight, ThrowingGameProjectileSettings shovel, ThrowingGameStandInstance[] instances,
        int points, Action<Body> settle, CancellationToken token)
    {
        if (instances.Length == 0) return DirectResult(flight, points);
        var bodies = instances.Select(instance => new Body(instance)).ToArray();
        if (FirstCollision(flight, shovel, bodies, shovelLength, token) is not { } first)
            return DirectResult(flight, points);

        var contact = new ThrowingGameLauncherContact(first.Point, -first.Normal, first.ProjectilePart, first.Tip);
        var embed = ChanceToStick(shovel, first);
        var clipped = CutFlight(flight, first, contact, target, shovel, embed);
        var hitBody = bodies[first.Index];
        var force = Vector3D.DotProduct(first.Velocity, first.Normal);
        var resistance = (1 + .15 * (1 - first.Softness)) * (1 - .55 * first.Softness);
        var denominator = 1 / shovel.MassKg + hitBody.EffectiveInverseMass(first.Point, first.Normal);
        var impulse = force > 0 ? force * resistance / denominator : 0;
        if (hitBody.InverseMass <= 0 || impulse <= 1e-8)
            return new(clipped, [], ThrowingGameStandHit.None, 0, first.Index, first.Index, embed);
        hitBody.Impulse(first.Point, impulse * first.Normal);
        hitBody.Reached = true;

        var disc = RoundDisc(target);
        var touchingTarget = bodies.Select(TouchesTarget).ToArray();
        var frames = new List<ThrowingGameStandFrame> { Frame(first.Time) };
        var partImpacts = new List<double>();
        var last = first.Index;
        double? targetHitTime = null;
        var participatingParts = 0;
        var nextFrame = FrameSeconds;
        var time = 0d;
        var minimumStepSize = Math.Clamp(instances.SelectMany(instance => instance.Part.Primitives)
            .Min(primitive => Math.Min(primitive.SizeX, Math.Min(primitive.SizeY, primitive.SizeZ))) / 3, .003, .018);
        for (var step = 0; time < SimulationSeconds && step < MaximumSteps; step++)
        {
            token.ThrowIfCancellationRequested();
            var maximumSpeed = 1d;
            foreach (var body in bodies)
                if (body.Reached)
                    maximumSpeed = Math.Max(maximumSpeed, body.Velocity.Length + body.Spin.Length * body.Radius);
            var dt = Math.Min(Math.Min(StepSeconds, minimumStepSize / maximumSpeed), SimulationSeconds - time);
            time += dt;
            foreach (var body in bodies)
            {
                if (!body.Reached || body.InverseMass <= 0) continue;
                body.Advance(dt);
                settle(body);
            }

            for (var a = 0; a < bodies.Length; a++)
            {
                var leading = bodies[a];
                for (var b = a + 1; b < bodies.Length; b++)
                {
                    var trailing = bodies[b];
                    if (!(leading.Reached || trailing.Reached) ||
                        !leading.Bounds.IntersectsWith(trailing.Bounds) ||
                        !PartOverlap(leading, trailing, out var overlap, out var softness))
                        continue;
                    if (!Collide(leading, trailing, overlap, softness)) continue;
                    var impactTime = first.Time + time;
                    if (partImpacts.Count == 0 || impactTime - partImpacts[^1] >= .09)
                        partImpacts.Add(impactTime);
                    if (!leading.Reached && leading.InverseMass > 0)
                    {
                        leading.Reached = true;
                        if (targetHitTime is null) last = a;
                    }
                    if (!trailing.Reached && trailing.InverseMass > 0)
                    {
                        trailing.Reached = true;
                        if (targetHitTime is null) last = b;
                    }
                }

                if (!leading.Reached) continue;
                var hitsDisc = TouchesTarget(leading);
                if (hitsDisc && HitDisc(leading, disc) && targetHitTime is null && !touchingTarget[a])
                {
                    targetHitTime = first.Time + time;
                    participatingParts = bodies.Count(body => body.Reached);
                    last = a;
                }
                touchingTarget[a] = hitsDisc;
            }

            if (time >= nextFrame)
            {
                frames.Add(Frame(first.Time + time));
                nextFrame += FrameSeconds;
            }
        }

        if (frames[^1].Time < first.Time + time) frames.Add(Frame(first.Time + time));
        return new(clipped, [.. frames], targetHitTime.HasValue ? ThrowingGameStandHit.Chain : ThrowingGameStandHit.None,
            targetHitTime.HasValue ? points : 0, first.Index, last, embed)
        {
            TargetHitTime = targetHitTime,
            ParticipatingParts = participatingParts,
            PartImpactTimes = [.. partImpacts]
        };

        ThrowingGameStandFrame Frame(double at) => new(at, [.. bodies.Select(body => body.Pose)]);

        bool TouchesTarget(Body body)
        {
            if (!body.Bounds.IntersectsWith(disc.Bounds)) return false;
            return body.Colliders.Any(shape => Overlap(shape, disc, out _));
        }
    }

    private static ThrowingGameStandTrial DirectResult(ThrowingGameLauncherTrial flight, int points) =>
        new(flight, [], flight.Result == ThrowingGameLauncherResult.Hit ? ThrowingGameStandHit.Direct : ThrowingGameStandHit.None,
            flight.Result == ThrowingGameLauncherResult.Hit ? points : 0, null, null, flight.EmbedChance)
        {
            TargetHitTime = flight.Result == ThrowingGameLauncherResult.Hit ? flight.Time : null
        };

    private static ShotCollision? FirstCollision(ThrowingGameLauncherTrial flight, ThrowingGameProjectileSettings shovel,
        Body[] bodies, double shovelLength, CancellationToken token)
    {
        var samples = flight.Samples;
        if (samples.Length == 0) return null;
        var center = shovel.Center.ToPoint();
        var startVelocity = flight.Speed * ThrowingGameLauncherAnimation.Aim(flight.Heading, flight.Angle);
        if (At(samples[0].Pose, samples[0].Time, startVelocity) is { } launchHit) return launchHit;
        for (var sample = 1; sample < samples.Length; sample++)
        {
            token.ThrowIfCancellationRequested();
            var before = samples[sample - 1];
            var after = samples[sample];
            var duration = after.Time - before.Time;
            if (duration <= 1e-9) continue;
            var velocity = (after.Pose.Transform(center) - before.Pose.Transform(center)) / duration;
            var travel = 0d;
            foreach (var template in ShovelHulls)
                foreach (var vertex in template.Vertices)
                    travel = Math.Max(travel, (after.Pose.Transform(vertex) - before.Pose.Transform(vertex)).Length);
            var subdivisions = (int)Math.Clamp(Math.Ceiling(travel / Math.Clamp(shovelLength * .017, .002, .008)), 1, 512);
            for (var step = 1; step <= subdivisions; step++)
            {
                var end = (double)step / subdivisions;
                if (At(Interpolate(before.Pose, after.Pose, end), before.Time + end * duration, velocity) is not { } hit)
                    continue;
                var start = (double)(step - 1) / subdivisions;
                for (var pass = 0; pass < 7; pass++)
                {
                    var mid = (start + end) / 2;
                    if (At(Interpolate(before.Pose, after.Pose, mid), before.Time + mid * duration, velocity) is { } nearer)
                    {
                        hit = nearer;
                        end = mid;
                    }
                    else start = mid;
                }
                if (hit.Time >= flight.Time - 1e-6 && flight.Contact is not null) return null;
                var worldToLocal = hit.Pose;
                if (worldToLocal.HasInverse)
                {
                    worldToLocal.Invert();
                    var localContact = worldToLocal.Transform(hit.Point);
                    hit = hit with { Velocity = (after.Pose.Transform(localContact) - before.Pose.Transform(localContact)) / duration };
                }
                return hit;
            }
        }
        return null;

        ShotCollision? At(Matrix3D pose, double time, Vector3D velocity)
        {
            var boundary = Rect3D.Empty;
            foreach (var template in ShovelHulls)
                foreach (var vertex in template.Vertices)
                    boundary.Union(pose.Transform(vertex));
            if (!bodies.Any(body => body.Bounds.IntersectsWith(boundary))) return null;
            for (var part = 0; part < ShovelHulls.Length; part++)
            {
                var source = ShovelHulls[part].At(pose);
                for (var index = 0; index < bodies.Length; index++)
                {
                    if (!bodies[index].Bounds.IntersectsWith(source.Bounds)) continue;
                    foreach (var destination in bodies[index].Colliders)
                    {
                        if (!Overlap(source, destination, out var overlap)) continue;
                        var projectile = ThrowingGameLauncherPrism.Parts[part].Part;
                        var inverse = pose;
                        var tip = false;
                        if (projectile == ThrowingGameProjectilePart.Blade && inverse.HasInverse)
                        {
                            inverse.Invert();
                            tip = inverse.Transform(overlap.Point).Y <= .044;
                        }
                        return new(index, time, pose, overlap.Point, overlap.Normal, velocity, projectile, tip, destination.Softness);
                    }
                }
            }
            return null;
        }
    }

    private static ThrowingGameLauncherTrial CutFlight(ThrowingGameLauncherTrial flight, ShotCollision impact,
        ThrowingGameLauncherContact contact, ThrowingGameRoundTarget target, ThrowingGameProjectileSettings shovel, double? embed)
    {
        var start = flight.Samples[0].Pose.Transform(shovel.Center.ToPoint());
        var durability = impact.ProjectilePart == ThrowingGameProjectilePart.Blade ? shovel.BladeDurability : shovel.HandleDurability;
        return flight with
        {
            Range = Math.Max(0, Vector3D.DotProduct(impact.Point - start, flight.Heading)),
            Closest = (target.Center - impact.Point).Length,
            Time = impact.Time, Result = ThrowingGameLauncherResult.Obstacle, Contact = contact,
            Remaining = Math.Max(0, durability - shovel.ContactDamage), EmbedChance = embed,
            Samples = [.. flight.Samples.TakeWhile(sample => sample.Time < impact.Time), new(impact.Time, impact.Pose)]
        };
    }

    private static double? ChanceToStick(ThrowingGameProjectileSettings shovel, ShotCollision impact)
    {
        if (!impact.Tip) return null;
        var direction = impact.Pose.Transform(BladeTipDirection);
        if (direction.LengthSquared < 1e-12) return 0;
        direction.Normalize();
        var degrees = Math.Acos(Math.Clamp(Vector3D.DotProduct(direction, impact.Normal), -1, 1)) * 180 / Math.PI;
        return impact.Softness * shovel.PenetrationChance(degrees);
    }

    private static Matrix3D Interpolate(Matrix3D a, Matrix3D b, double t)
    {
        return new(Mix(a.M11, b.M11), Mix(a.M12, b.M12), Mix(a.M13, b.M13), 0,
            Mix(a.M21, b.M21), Mix(a.M22, b.M22), Mix(a.M23, b.M23), 0,
            Mix(a.M31, b.M31), Mix(a.M32, b.M32), Mix(a.M33, b.M33), 0,
            Mix(a.OffsetX, b.OffsetX), Mix(a.OffsetY, b.OffsetY), Mix(a.OffsetZ, b.OffsetZ), 1);

        double Mix(double from, double to) => from + (to - from) * t;
    }

    private static bool PartOverlap(Body a, Body b, out Contact contact, out double softness)
    {
        contact = default;
        softness = 0;
        var found = false;
        foreach (var one in a.Colliders)
            foreach (var other in b.Colliders)
            {
                if (!Overlap(one, other, out var overlap) || found && overlap.Depth <= contact.Depth) continue;
                found = true;
                contact = overlap;
                softness = (one.Softness + other.Softness) / 2;
            }
        return found;
    }

    private static bool Collide(Body a, Body b, Contact contact, double softness)
    {
        var relative = a.AtPoint(contact.Point) - b.AtPoint(contact.Point);
        var speed = Vector3D.DotProduct(relative, contact.Normal);
        var sum = a.InverseMass + b.InverseMass;
        if (sum <= 0) return false;
        var shift = .7 * Math.Max(0, contact.Depth - .0003) / sum;
        a.Move(-shift * a.InverseMass * contact.Normal);
        b.Move(shift * b.InverseMass * contact.Normal);
        if (speed <= .0001) return false;

        var denominator = a.EffectiveInverseMass(contact.Point, contact.Normal) + b.EffectiveInverseMass(contact.Point, contact.Normal);
        var impulse = (1 + .2 * (1 - softness)) * speed / denominator;
        a.Impulse(contact.Point, -impulse * contact.Normal);
        b.Impulse(contact.Point, impulse * contact.Normal);
        return true;
    }

    private static bool HitDisc(Body body, Collider disc)
    {
        foreach (var shape in body.Colliders)
        {
            if (!Overlap(shape, disc, out var overlap)) continue;
            var speed = Vector3D.DotProduct(body.AtPoint(overlap.Point), overlap.Normal);
            if (speed <= .0001) continue;
            body.Move(-overlap.Depth * overlap.Normal);
            var impulse = speed / body.EffectiveInverseMass(overlap.Point, overlap.Normal);
            body.Impulse(overlap.Point, -impulse * overlap.Normal);
            return true;
        }
        return false;
    }

    private readonly record struct ShotCollision(int Index, double Time, Matrix3D Pose, Point3D Point, Vector3D Normal,
        Vector3D Velocity, ThrowingGameProjectilePart ProjectilePart, bool Tip, double Softness);
}
