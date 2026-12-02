using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal readonly record struct ThrowingGameTrialContact(Vector3D Normal, double Depth);

internal sealed class ThrowingGameTrialBall(Point3D floor, Point3D position, Vector3D velocity, double radius)
{
    internal Point3D Position { get; set; } = position;
    internal Vector3D Velocity { get; set; } = velocity;
    internal double Radius { get; } = radius;
    internal bool HasContact { get; set; }
    internal Point3D? FirstContact { get; set; }
    internal bool Resting { get; set; }
    internal bool Escaped { get; set; }

    internal Point3D Floor { get; } = floor;
    internal double RestTime { get; set; }
    internal bool Supported { get; set; }
    internal bool MovedByBall { get; set; }
    internal bool IsActive => !Resting && !Escaped;

    internal ThrowingGameTrialBall Copy() => (ThrowingGameTrialBall)MemberwiseClone();
}

internal sealed partial class ThrowingGameTrialSimulation
{
    internal const int MaximumBalls = 48;
    private const double Gravity = 9.81;
    private const double TickSeconds = 1d / 120;
    private const double MaximumFrameTime = .1;
    private const int MaximumSubsteps = 16;
    private const int ContactPasses = 3;
    private const double Restitution = .5;
    private const double MinimumBounceSpeed = .65;
    private const double RollingResistance = .18;
    private const double RestSpeed = .022;
    private const double RestDuration = .35;

    private readonly List<ThrowingGameTrialBall> _balls = [];
    private readonly ThrowingGamePerspective _view;
    private readonly Func<Point3D, double, ThrowingGameTrialContact?> _contact;
    private readonly double _escapeDistance;
    private readonly ThrowingGameGravityOrientation? _gravityOrientation;
    private readonly Func<Point3D, double, bool>? _outsideScene;
    private readonly bool _useSideDepth;
    private bool PlanarSide => _view == ThrowingGamePerspective.Side && !_useSideDepth;
    private Vector3D _up;
    private Vector3D _gravity;
    private (double X, double Y, double Z)? _rotation;
    private double _pending;

    internal ThrowingGameTrialSimulation(ThrowingGameCalibrationPose pose, ThrowingGamePerspective view,
        Func<Point3D, double, ThrowingGameTrialContact?> contact, double escapeDistance = 100,
        ThrowingGameGravityOrientation? gravityOrientation = null,
        Func<Point3D, double, bool>? outsideScene = null, bool useSideDepth = false)
    {
        _view = view;
        _contact = contact;
        _escapeDistance = escapeDistance > 0 && double.IsFinite(escapeDistance) ? escapeDistance : 100;
        _gravityOrientation = view == ThrowingGamePerspective.Top ? gravityOrientation : null;
        _outsideScene = outsideScene;
        _useSideDepth = view == ThrowingGamePerspective.Side && useSideDepth;
        UpdateCalibration(pose);
    }

    internal IReadOnlyList<ThrowingGameTrialBall> Balls => _balls;
    internal bool IsActive => _balls.Any(ball => ball.IsActive);

    internal static Vector3D CalibratedUp(ThrowingGameCalibrationPose pose, ThrowingGamePerspective view)
    {
        var up = ThrowingGameCalibrationProjection.ObjectRotation(pose).Transform(new Vector3D(0, 1, 0));
        if (view == ThrowingGamePerspective.Side) up.Z = 0;
        if (up.LengthSquared < 1e-10) return new Vector3D(0, 1, 0);
        up.Normalize();
        return up;
    }

    internal void UpdateCalibration(ThrowingGameCalibrationPose pose)
    {
        var rotation = (pose.RotationX, pose.RotationY, pose.RotationZ);
        if (_rotation == rotation) return;
        _rotation = rotation;
        _up = _gravityOrientation?.Up ?? CalibratedUp(pose, _view);
        _gravity = -Gravity * _up;
        RecheckContacts();
    }

    internal void RecheckContacts()
    {
        foreach (var ball in _balls) Wake(ball);
    }

    internal bool TryFire(Point3D startFloor, Point3D? aim, double height, double speed, double radius)
    {
        if (_balls.Count >= MaximumBalls || !Finite(startFloor) || !(height >= 0) || !double.IsFinite(height)
            || !(speed >= 0) || !double.IsFinite(speed) || !(radius > 0) || !double.IsFinite(radius)
            || speed > 0 && (aim is not { } target || !Finite(target)))
            return false;

        if (PlanarSide) startFloor.Z = 0;
        var center = startFloor + (height + radius) * _up;
        if (!Finite(center)) return false;
        var velocity = new Vector3D();
        if (speed > 0)
        {
            var direction = aim!.Value - center;
            if (PlanarSide) direction.Z = 0;
            if (direction.LengthSquared < 1e-12) return false;
            direction.Normalize();
            velocity = speed * direction;
        }
        return TryFire(new ThrowingGameTrialLaunch(startFloor, center, velocity, radius));
    }

    internal bool TryFire(ThrowingGameTrialLaunch launch)
    {
        if (_balls.Count >= MaximumBalls || !Finite(launch.Floor) || !Finite(launch.Center)
            || !double.IsFinite(launch.Velocity.LengthSquared)
            || !(launch.Radius > 0) || !double.IsFinite(launch.Radius))
            return false;

        var floor = launch.Floor;
        var center = launch.Center;
        var velocity = launch.Velocity;
        if (PlanarSide)
        {
            floor.Z = 0;
            center.Z = 0;
            velocity.Z = 0;
        }
        var ball = new ThrowingGameTrialBall(floor, center, velocity, launch.Radius);
        StopOutsideScene(ball);
        _balls.Add(ball);
        return true;
    }

    internal void Clear()
    {
        _balls.Clear();
        _pending = 0;
    }

    internal void Advance(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0 || !IsActive) return;
        _pending += Math.Min(seconds, MaximumFrameTime);
        while (_pending + 1e-12 >= TickSeconds && IsActive)
        {
            _pending = Math.Max(0, _pending - TickSeconds);
            Step();
        }
    }

    private void Step()
    {
        var maximumSpeed = 0d;
        var minimumRadius = double.PositiveInfinity;
        foreach (var ball in _balls)
        {
            if (ball.Escaped) continue;
            maximumSpeed = Math.Max(maximumSpeed, ball.Velocity.Length);
            minimumRadius = Math.Min(minimumRadius, ball.Radius);
        }
        var maximumTravel = (maximumSpeed + Gravity * TickSeconds) * TickSeconds;
        var steps = (int)Math.Clamp(Math.Ceiling(maximumTravel / (.45 * minimumRadius)), 1, MaximumSubsteps);
        var elapsed = TickSeconds / steps;
        for (var step = 0; step < steps; step++) StepContacts(elapsed);
    }

    private void StepContacts(double elapsed)
    {
        foreach (var ball in _balls)
        {
            if (!ball.IsActive) continue;
            ball.Supported = false;
            ball.Velocity += _gravity * elapsed;
            ball.Position += ball.Velocity * elapsed;
            ResolveSurface(ball, elapsed);
        }

        for (var pass = 0; pass < ContactPasses && ResolvePairs(); pass++)
        {
            foreach (var ball in _balls)
            {
                if (!ball.MovedByBall) continue;
                ball.MovedByBall = false;
                ResolveSurface(ball, 0);
            }
        }

        foreach (var ball in _balls)
        {
            if (!ball.IsActive) continue;
            if (ball.Supported && ball.Velocity.Length < RestSpeed)
            {
                ball.RestTime += elapsed;
                if (ball.RestTime >= RestDuration)
                {
                    ball.Resting = true;
                    ball.Velocity = new Vector3D();
                }
            }
            else ball.RestTime = 0;

            var offset = ball.Position - ball.Floor;
            if (Vector3D.DotProduct(offset, _up) < -_escapeDistance || offset.LengthSquared > 4 * _escapeDistance * _escapeDistance)
                Escape(ball);
        }
    }

    private void ResolveSurface(ThrowingGameTrialBall ball, double elapsed)
    {
        if (StopOutsideScene(ball) || _contact(ball.Position, ball.Radius) is not { Depth: > 0 } contact) return;
        var normal = contact.Normal;
        if (PlanarSide) normal.Z = 0;
        if (normal.LengthSquared < 1e-12) return;
        normal.Normalize();
        ball.Position += normal * contact.Depth;
        ball.FirstContact ??= ball.Position;
        ball.HasContact = true;
        if (StopOutsideScene(ball)) return;
        ball.Supported |= Vector3D.DotProduct(normal, _up) > .05;

        var normalSpeed = Vector3D.DotProduct(ball.Velocity, normal);
        if (normalSpeed < -MinimumBounceSpeed)
        {
            var tangent = ball.Velocity - normalSpeed * normal;
            ball.Velocity = .9 * tangent - Restitution * normalSpeed * normal;
        }
        else if (normalSpeed < 0)
        {
            var tangentGravity = _gravity - Vector3D.DotProduct(_gravity, normal) * normal;
            // A solid sphere in rolling contact retains 5/7 of the tangential acceleration.
            var rolling = ball.Velocity - normalSpeed * normal - (2d / 7) * elapsed * tangentGravity;
            var rollingSpeed = rolling.Length;
            var remaining = Math.Max(0, rollingSpeed - RollingResistance * elapsed);
            ball.Velocity = rollingSpeed > 0 ? rolling * (remaining / rollingSpeed) : rolling;
        }
    }

    private bool StopOutsideScene(ThrowingGameTrialBall ball)
    {
        if (_outsideScene?.Invoke(ball.Position, ball.Radius) != true) return false;
        Escape(ball);
        return true;
    }

    private static void Escape(ThrowingGameTrialBall ball)
    {
        ball.Escaped = true;
        ball.Velocity = new Vector3D();
    }

    private bool ResolvePairs()
    {
        var moved = false;
        for (var index = 0; index < _balls.Count; index++)
        {
            var first = _balls[index];
            if (first.Escaped) continue;
            for (var following = index + 1; following < _balls.Count; following++)
            {
                var second = _balls[following];
                if (!second.Escaped && (first.IsActive || second.IsActive))
                    moved |= ResolvePair(first, second);
            }
        }
        return moved;
    }

    private bool ResolvePair(ThrowingGameTrialBall first, ThrowingGameTrialBall second)
    {
        var separation = second.Position - first.Position;
        var combinedRadius = first.Radius + second.Radius;
        if (separation.LengthSquared > combinedRadius * combinedRadius + 1e-12) return false;
        var distance = separation.Length;
        var normal = distance > 1e-8 ? separation / distance : SeparationAxis();
        var penetration = Math.Max(0, combinedRadius - distance);
        var closingSpeed = Vector3D.DotProduct(second.Velocity - first.Velocity, normal);
        if (closingSpeed < -.16 || penetration > .1 * Math.Min(first.Radius, second.Radius))
        {
            Wake(first);
            Wake(second);
        }

        // Sphere mass is proportional to the cube of its radius. Very small contacts leave settled balls still.
        var massRatio = Math.Pow(first.Radius / second.Radius, 3);
        var firstShare = first.Resting ? 0 : second.Resting ? 1 : 1 / (1 + massRatio);
        var secondShare = 1 - firstShare;
        var upward = Vector3D.DotProduct(normal, _up);
        first.Supported |= upward < -.05;
        second.Supported |= upward > .05;
        if (closingSpeed < 0)
        {
            var bounce = closingSpeed < -.28 ? Restitution : 0;
            var impulse = -(1 + bounce) * closingSpeed * normal;
            first.Velocity -= firstShare * impulse;
            second.Velocity += secondShare * impulse;
        }

        if (penetration <= 1e-8)
        {
            if (closingSpeed < 0) RecordFirstContacts();
            return false;
        }
        first.Position -= firstShare * penetration * normal;
        second.Position += secondShare * penetration * normal;
        RecordFirstContacts();
        first.MovedByBall |= firstShare > 0;
        second.MovedByBall |= secondShare > 0;
        return true;

        void RecordFirstContacts()
        {
            first.FirstContact ??= first.Position;
            second.FirstContact ??= second.Position;
        }
    }

    private Vector3D SeparationAxis()
    {
        var axis = new Vector3D(_up.Y, -_up.X, 0);
        if (axis.LengthSquared < 1e-10) return new Vector3D(1, 0, 0);
        axis.Normalize();
        return axis;
    }

    private static void Wake(ThrowingGameTrialBall ball)
    {
        if (!ball.Resting) return;
        ball.Resting = false;
        ball.RestTime = 0;
    }

    private static bool Finite(Point3D point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);
}
