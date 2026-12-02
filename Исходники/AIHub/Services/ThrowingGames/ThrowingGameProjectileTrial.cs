using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameProjectileImpact(ThrowingGameProjectilePart Part, bool Tip, bool Stuck,
    double Deviation, double Chance, int Remaining, int Damage);

internal sealed class ThrowingGameProjectileTrial
{
    internal const double StepSeconds = 1d / 240;
    internal const double DefaultClearance = 2;
    internal const double MinimumClearance = .3;
    internal const double MaximumClearance = 3;
    internal const double ImpactObservationSeconds = .5;
    private const double Gravity = 9.81;
    private const double ThrowForceOverWeight = 1.10;
    private const double ThrowPushSeconds = .18;
    private static readonly Vector3D Up = new(0, 1, 0);
    private static readonly Vector3D TipDirection = new(-.015, -.275, 0);
    private static readonly (Point3D Point, ThrowingGameProjectilePart Part)[] Vertices = ThrowingGameProjectileGeometry.Hulls
        .SelectMany(hull => hull.Vertices().Select(point => (point, hull.Part))).ToArray();
    private static readonly Quaternion HorizontalRotation = new Quaternion(new Vector3D(1, 0, 0), -90)
        * new Quaternion(new Vector3D(0, 0, 1), -Math.Atan2(.62, .20) * 180 / Math.PI);
    private readonly ThrowingGameProjectileSettings _settings;
    private readonly Func<double> _roll;
    private readonly Point3D _center;
    private readonly Matrix3D _inverseSpecificInertia;
    private readonly Quaternion _releaseRotation;
    private Point3D _position;
    private Quaternion _rotation;
    private Vector3D _velocity;
    private Vector3D _angularMomentum;
    private double _elapsed;
    private double? _firstImpactTime;
    private Quaternion _firstImpactRotation;
    private double _turnAtFirstImpact;
    private double _restTime;
    private bool _bladeTouching;
    private bool _handleTouching;

    internal ThrowingGameProjectileTrial(ThrowingGameProjectileSettings settings, double startAngle,
        Func<double>? roll = null, double clearance = DefaultClearance, bool horizontalThrow = false)
    {
        _settings = settings;
        _roll = roll ?? Random.Shared.NextDouble;
        _center = settings.Center.ToPoint();
        // Normalize before inversion so a light projectile at the edge uses the same precision as a heavy one.
        var inertia = ThrowingGameProjectileMassDistribution.Create(1, _center).Inertia;
        inertia.Invert();
        _inverseSpecificInertia = inertia;
        IsHorizontalThrow = horizontalThrow;
        StartInclination = horizontalThrow ? 0 : Math.Clamp(startAngle, 0, 90);
        var release = ReleasePose(StartInclination, clearance, out _rotation);
        _releaseRotation = _rotation;
        _position = release.Transform(_center);
        if (horizontalThrow)
        {
            var direction = release.Transform(TipDirection);
            direction.Y = 0;
            direction.Normalize();
            // Convert the short push into release velocity. After release, only gravity and air act.
            _velocity = direction * (ThrowForceOverWeight * Gravity * ThrowPushSeconds);
            EstimatedTravel = _velocity * Math.Sqrt(2 * clearance / Gravity);
        }
        BladeRemaining = settings.BladeDurability;
        HandleRemaining = settings.HandleDurability;
    }

    internal int BladeRemaining { get; private set; }
    internal int HandleRemaining { get; private set; }
    internal double StartInclination { get; }
    internal bool IsHorizontalThrow { get; }
    internal Vector3D EstimatedTravel { get; }
    internal bool Resting { get; private set; }
    internal bool Stuck { get; private set; }
    internal bool Finished => Stuck || Resting || _elapsed >= 7;
    internal double? SecondsAfterFirstImpact => _elapsed - _firstImpactTime;
    internal double AirTurn => _firstImpactTime is null ? TurnFrom(_releaseRotation) : _turnAtFirstImpact;
    internal double PeakTurn { get; private set; }
    internal double PeakRebound { get; private set; }
    internal event Action<ThrowingGameProjectileImpact>? Impact;
    internal Matrix3D Pose => PoseAt(_center, _position, _rotation);

    internal static Matrix3D HorizontalReleasePose(double clearance) => ReleasePose(0, clearance, out _);

    private static Matrix3D ReleasePose(double inclination, double clearance, out Quaternion orientation)
    {
        var horizontal = Matrix3D.Identity;
        horizontal.Rotate(HorizontalRotation);
        var normal = Vector3D.CrossProduct(horizontal.Transform(TipDirection), -Up);
        orientation = new Quaternion(normal, inclination) * HorizontalRotation;
        var pose = Matrix3D.Identity;
        pose.Rotate(orientation);
        var vertices = Vertices.Select(vertex => pose.Transform(vertex.Point)).ToArray();
        pose.Translate(new(-(vertices.Min(point => point.X) + vertices.Max(point => point.X)) / 2,
            clearance - vertices.Min(point => point.Y),
            -(vertices.Min(point => point.Z) + vertices.Max(point => point.Z)) / 2));
        return pose;
    }

    internal static Matrix3D PoseAt(Point3D center, Point3D worldCenter, Quaternion rotation)
    {
        var transform = Matrix3D.Identity;
        transform.Translate(new(-center.X, -center.Y, -center.Z));
        transform.Rotate(rotation);
        transform.Translate(new(worldCenter.X, worldCenter.Y, worldCenter.Z));
        return transform;
    }

    internal void Step()
    {
        var subdivisions = _firstImpactTime is null ? 1 : 3;
        for (var index = 0; index < subdivisions && !Finished; index++)
            Integrate(StepSeconds / subdivisions);
    }

    private void Integrate(double seconds)
    {
        _elapsed += seconds;
        ApplyAir(seconds);
        _velocity.Y -= Gravity * seconds;
        _position += _velocity * seconds;
        var angularVelocity = ApplyInverseInertia(_angularMomentum);
        var spin = angularVelocity.Length;
        if (spin > 1e-8)
        {
            _rotation = new Quaternion(angularVelocity / spin, spin * seconds * 180 / Math.PI) * _rotation;
            _rotation.Normalize();
        }

        var pose = Pose;
        Span<Vector3D> vertices = stackalloc Vector3D[Vertices.Length];
        var blade = 0;
        var handle = 0;
        var bladeHeight = double.PositiveInfinity;
        var handleHeight = double.PositiveInfinity;
        for (var index = 0; index < Vertices.Length; index++)
        {
            var vertex = Vertices[index];
            var world = pose.Transform(vertex.Point);
            vertices[index] = world - _position;
            if (vertex.Part == ThrowingGameProjectilePart.Blade && world.Y < bladeHeight)
            {
                blade = index;
                bladeHeight = world.Y;
            }
            if (vertex.Part == ThrowingGameProjectilePart.Handle && world.Y < handleHeight)
            {
                handle = index;
                handleHeight = world.Y;
            }
        }

        var bottom = Math.Min(bladeHeight, handleHeight);
        if (SecondsAfterFirstImpact is >= 0 and <= ImpactObservationSeconds)
        {
            PeakTurn = Math.Max(PeakTurn, TurnFrom(_firstImpactRotation));
            PeakRebound = Math.Max(PeakRebound, bottom);
        }
        var correction = Math.Max(0, -bottom);
        _position.Y += correction;
        bladeHeight += correction;
        handleHeight += correction;
        if (bladeHeight > ThrowingGameProjectileGround.ReleaseGap) _bladeTouching = false;
        if (handleHeight > ThrowingGameProjectileGround.ReleaseGap) _handleTouching = false;
        if (bottom > ThrowingGameProjectileGround.ImpactBand || (bottom > 0 && _firstImpactTime is null))
        {
            _restTime = 0;
            return;
        }

        var inertia = WorldInverseSpecificInertia();
        var momentumPerMass = _angularMomentum / _settings.MassKg;
        var floorSpin = inertia.Transform(momentumPerMass);
        var bladeHit = bottom <= 0 && IsNewContact(_bladeTouching, bladeHeight, vertices[blade], floorSpin);
        var handleHit = bottom <= 0 && IsNewContact(_handleTouching, handleHeight, vertices[handle], floorSpin);
        if (bladeHit && bladeHeight <= handleHeight) HitBlade();
        if (Stuck) return;
        if (handleHit)
        {
            _handleTouching = true;
            ReportImpact(ThrowingGameProjectilePart.Handle, false, pose);
        }
        if (bladeHit && !_bladeTouching) HitBlade();
        if (Stuck) return;

        Span<ThrowingGameProjectileGround.Contact> contacts = stackalloc ThrowingGameProjectileGround.Contact[Vertices.Length];
        var count = 0;
        for (var index = 0; index < vertices.Length; index++)
        {
            var gap = Math.Max(0, vertices[index].Y + _position.Y);
            if (gap > ThrowingGameProjectileGround.ContactBand) continue;
            var newImpact = Vertices[index].Part == ThrowingGameProjectilePart.Blade ? bladeHit : handleHit;
            contacts[count++] = new(vertices[index], gap, newImpact && gap <= ThrowingGameProjectileGround.ImpactBand);
        }
        var floor = contacts[..count];
        ThrowingGameProjectileGround.Solve(floor, seconds, inertia, ref _velocity, ref momentumPerMass);
        _angularMomentum = momentumPerMass * _settings.MassKg;
        _restTime = ThrowingGameProjectileGround.IsAtRest(floor, vertices, _velocity, inertia.Transform(momentumPerMass))
            ? _restTime + seconds : 0;
        if (_restTime >= ThrowingGameProjectileGround.RestSeconds)
        {
            _position.Y -= Math.Max(0, bottom);
            _velocity = _angularMomentum = new();
            Resting = true;
        }

        void HitBlade()
        {
            _bladeTouching = true;
            ReportImpact(ThrowingGameProjectilePart.Blade, Vertices[blade].Point.Y < .001, pose);
        }
    }

    private bool IsNewContact(bool touching, double height, Vector3D arm, Vector3D spin) =>
        !touching && height <= ThrowingGameProjectileGround.ImpactBand
        && ThrowingGameProjectileGround.PointVelocity(_velocity, spin, arm).Y < -1e-6;

    private void ReportImpact(ThrowingGameProjectilePart part, bool tip, Matrix3D pose)
    {
        if (_firstImpactTime is null)
        {
            _firstImpactTime = _elapsed;
            _firstImpactRotation = _rotation;
            _turnAtFirstImpact = TurnFrom(_releaseRotation);
        }
        var remaining = part == ThrowingGameProjectilePart.Blade ? BladeRemaining : HandleRemaining;
        var lost = Math.Min(remaining, _settings.ContactDamage);
        var deviation = 0d;
        var chance = 0d;
        if (tip && remaining > 0)
        {
            var outward = pose.Transform(TipDirection);
            outward.Normalize();
            deviation = Math.Acos(Math.Clamp(Vector3D.DotProduct(outward, -Up), -1, 1)) * 180 / Math.PI;
            chance = _settings.PenetrationChance(deviation);
            Stuck = chance >= 1 || chance > 0 && _roll() < chance;
            if (Stuck) _position.Y -= .035;
        }
        remaining -= lost;
        if (part == ThrowingGameProjectilePart.Blade) BladeRemaining = remaining;
        else HandleRemaining = remaining;
        Impact?.Invoke(new(part, tip, Stuck, deviation, chance, remaining, lost));
    }

    private void ApplyAir(double seconds)
    {
        if (_velocity.LengthSquared < 1e-14 && _angularMomentum.LengthSquared < 1e-14) return;
        var orientation = Matrix3D.Identity;
        orientation.Rotate(_rotation);
        var inverse = orientation;
        inverse.Invert();
        var velocity = inverse.Transform(_velocity);
        var momentum = inverse.Transform(_angularMomentum);
        ThrowingGameProjectileAir.Apply(seconds, _settings.MassKg, _center, _inverseSpecificInertia, ref velocity, ref momentum);
        _velocity = orientation.Transform(velocity);
        _angularMomentum = orientation.Transform(momentum);
    }

    private double TurnFrom(Quaternion start)
    {
        var dot = Math.Abs(start.X * _rotation.X + start.Y * _rotation.Y + start.Z * _rotation.Z + start.W * _rotation.W);
        return 2 * Math.Acos(Math.Min(1, dot)) * 180 / Math.PI;
    }

    private Vector3D ApplyInverseInertia(Vector3D force) => WorldInverseSpecificInertia().Transform(force) / _settings.MassKg;

    private Matrix3D WorldInverseSpecificInertia()
    {
        var rotate = Matrix3D.Identity;
        rotate.Rotate(_rotation);
        var inverse = rotate;
        inverse.Invert();
        return inverse * _inverseSpecificInertia * rotate;
    }
}
