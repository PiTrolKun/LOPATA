using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameLauncherPlayback { Run, Throw, Combined }

internal readonly record struct ThrowingGameLauncherLimb(Point3D Start, Point3D Joint, Point3D End);

internal sealed record ThrowingGameLauncherFrame(Point3D Footing, Point3D Pelvis, Point3D Chest, Point3D Head,
    Vector3D Right, Vector3D Facing, ThrowingGameLauncherLimb LeftLeg, ThrowingGameLauncherLimb RightLeg,
    ThrowingGameLauncherLimb LeftArm, ThrowingGameLauncherLimb RightArm, double GripOpening, Matrix3D ShovelPose);

internal sealed class ThrowingGameLauncherAnimation(ThrowingGameLauncherRun run, Vector3D facing,
    Func<double, Point3D> footing, Func<Point3D, Point3D, Point3D>? ground = null, double modelScale = 1)
{
    internal static readonly double ShovelLength = ThrowingGameProjectileGeometry.Hulls
        .SelectMany(hull => hull.Vertices()).Max(vertex => ((Vector3D)vertex).Length);
    internal static readonly double Height = ShovelLength / ThrowingGameTopObjectSizes.ShovelToThrowerRatio;
    internal static readonly Point3D Grip = new(.17, .89, 0);
    private static readonly Vector3D Up = new(0, 1, 0);
    private const double Windup = .44;
    private const double Recovery = .74;
    private const double StepLength = .47;

    internal double ModelScale => modelScale;

    internal double ReleaseTime(ThrowingGameLauncherPlayback mode) => mode switch
    {
        ThrowingGameLauncherPlayback.Run => double.PositiveInfinity,
        ThrowingGameLauncherPlayback.Throw => Windup,
        _ => run.ReleaseTime + RunDelay
    };

    internal double Duration(ThrowingGameLauncherPlayback mode) => mode switch
    {
        ThrowingGameLauncherPlayback.Run => run.StopTime + .45,
        ThrowingGameLauncherPlayback.Throw => Windup + Recovery,
        _ => Math.Max(run.StopTime + RunDelay, ReleaseTime(mode) + Recovery)
    };

    private double RunDelay => Math.Max(0, Windup - run.ReleaseTime);

    internal int FootstepCount(double seconds)
    {
        var (distance, _) = run.Sample(Math.Min(seconds, ReleaseTime(ThrowingGameLauncherPlayback.Combined)) - RunDelay);
        // The leg cycle plants the two feet half a stride apart.
        return (int)Math.Floor(2 * distance / (Height * ModelScale * StepLength) + 1e-8);
    }

    internal ThrowingGameLauncherFrame Sample(double time, double elevation, ThrowingGameLauncherPlayback mode,
        Vector3D? aim = null)
    {
        var (distance, speed) = mode switch
        {
            ThrowingGameLauncherPlayback.Throw => (0d, 0d),
            ThrowingGameLauncherPlayback.Run => run.Sample(time),
            _ => run.Sample(time - RunDelay)
        };
        var release = time - ReleaseTime(mode);
        var weight = Smooth(Math.Min(1, speed / 1.15));
        var height = Height * ModelScale;
        var stride = height * StepLength;
        var phase = distance / stride;
        var at = footing(distance);
        var right = Vector3D.CrossProduct(Up, facing);
        var preparation = Curve(release, 0, .8, -.45, 0);
        var turn = new Quaternion(Up, preparation * 34);
        var torso = Matrix3D.Identity;
        torso.Rotate(turn);
        var chestRight = torso.Transform(right);
        var chestFacing = torso.Transform(facing);
        var bob = weight * (.009 - .012 * Math.Cos(4 * Math.PI * phase));
        var hip = Body(0, .51 + bob, 0);
        var chest = hip + height * ((.24 - .02 * weight) * Up + (.034 * weight + .034 * Math.Max(0, -preparation)) * facing);
        var head = chest + height * (.136 * Up + .021 * chestFacing);

        var leftLeg = Leg(-1, .5);
        var rightLeg = Leg(1, 0);
        var leftShoulder = chest - height * .138 * chestRight;
        var rightShoulder = chest + height * .138 * chestRight;
        var leftHand = ArmPosition(-1, .59, .09 + .08 * weight * Math.Cos(2 * Math.PI * phase));
        var rightHand = ArmPosition(1, Curve(release, .65, .79, .61, .65),
            Curve(release, .11, -.185, .37, .11));
        var leftArm = new ThrowingGameLauncherLimb(leftShoulder, Bend(leftShoulder, leftHand, .158 * height, -chestRight - Up), leftHand);
        var rightArm = new ThrowingGameLauncherLimb(rightShoulder, Bend(rightShoulder, rightHand, .171 * height, chestRight - Up), rightHand);
        var open = release >= 0 ? 1 - Smooth(release / .38) : 0;
        var heldAngle = Curve(release, 22, 57, -22, 22, elevation);
        var holdHeading = facing;
        if (aim is { } aimDirection)
        {
            holdHeading += (aimDirection - facing) * Smooth((release + Windup) / Windup);
            if (holdHeading.LengthSquared < 1e-10) holdHeading = aimDirection;
            else holdHeading.Normalize();
        }
        return new(at, hip, chest, head, right, facing, leftLeg, rightLeg, leftArm, rightArm,
            open, ShovelAt(rightHand, holdHeading, heldAngle, ModelScale));

        Point3D Body(double x, double y, double z) => at + height * (x * right + y * Up + z * facing);

        Point3D ArmPosition(int sign, double y, double z)
        {
            var hand = at + height * (sign * .216 * chestRight + y * Up + z * chestFacing);
            var shoulder = sign < 0 ? leftShoulder : rightShoulder;
            var reach = hand - shoulder;
            return reach.Length > height * .33 ? shoulder + reach * (height * .33 / reach.Length) : hand;
        }

        ThrowingGameLauncherLimb Leg(int sign, double offset)
        {
            var cycle = phase + offset;
            var step = Math.Floor(cycle);
            var local = cycle - step;
            const double stanceEnd = .61;
            var swing = Math.Clamp((local - stanceEnd) / (1 - stanceEnd), 0, 1);
            // Stance is a world-space foothold until this foot begins its swing.
            var planted = (step - offset + .30 + Smooth(swing)) * stride;
            var foot = Body(sign * .089, 0, sign * .019 + weight * (planted - distance) / height);
            if (ground is not null) foot = ground(at, foot);
            foot.Y += height * (.05 + weight * .102 * Math.Sin(Math.PI * swing));
            var from = hip + height * sign * .083 * right;
            return new(from, Bend(from, foot, .25 * height, facing), foot);
        }
    }

    internal static Vector3D Aim(Vector3D heading, double elevation)
    {
        var radians = elevation * Math.PI / 180;
        return Math.Cos(radians) * heading + Math.Sin(radians) * Up;
    }

    private static Matrix3D ShovelAt(Point3D hand, Vector3D forward, double elevation, double scale)
    {
        var y = -Aim(forward, elevation);
        var x = Vector3D.CrossProduct(Up, forward);
        var z = Vector3D.CrossProduct(x, y);
        var pose = new Matrix3D(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        pose.Scale(new(scale, scale, scale));
        pose.Translate(hand - pose.Transform(Grip));
        return pose;
    }

    private static Point3D Bend(Point3D start, Point3D end, double segment, Vector3D direction)
    {
        var straight = end - start;
        var distance = straight.Length;
        if (distance < 1e-8) return start;
        straight /= distance;
        direction -= straight * Vector3D.DotProduct(straight, direction);
        if (direction.LengthSquared < 1e-8) return start + straight * (distance / 2);
        direction.Normalize();
        return start + straight * (distance / 2) + direction * Math.Sqrt(Math.Max(0, segment * segment - distance * distance / 4));
    }

    private static double Curve(double time, double idle, double windup, double follow, double final, double? release = null)
    {
        if (time <= -Windup) return idle;
        if (time < -.16) return Blend(idle, windup, (time + Windup) / (Windup - .16));
        var middle = release ?? (windup + follow) / 2;
        if (time < 0) return Blend(windup, middle, (time + .16) / .16);
        if (time < .22) return Blend(middle, follow, time / .22);
        return Blend(follow, final, (time - .22) / (Recovery - .22));
    }

    private static double Blend(double a, double b, double t) => a + (b - a) * Smooth(t);

    private static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
