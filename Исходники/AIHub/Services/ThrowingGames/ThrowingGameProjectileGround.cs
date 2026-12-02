using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameProjectileGround
{
    internal const double ContactBand = .006;
    internal const double ImpactBand = .0015;
    internal const double ReleaseGap = .008;
    internal const double RestSeconds = .20;
    private const double RestSpeed = .065;
    private const double SupportMargin = .008;
    private const double Friction = .45;
    private const double RollingResistanceArm = .004;
    private const double Restitution = .34;
    private const double BounceSpeed = .60;
    private static readonly Vector3D Up = new(0, 1, 0);

    internal struct Contact(Vector3D arm, double gap, bool newImpact)
    {
        internal readonly Vector3D Arm = arm;
        internal readonly double Gap = gap;
        internal readonly bool NewImpact = newImpact;
        internal double NormalMass;
        internal double TargetSpeed;
        internal double NormalImpulse;
        internal Vector3D FrictionImpulse;
    }

    internal static void Solve(Span<Contact> contacts, double seconds, Matrix3D inverseInertia,
        ref Vector3D velocity, ref Vector3D momentumPerMass)
    {
        var spin = inverseInertia.Transform(momentumPerMass);
        foreach (ref var contact in contacts)
        {
            contact.NormalMass = 1 / InverseMass(inverseInertia, contact.Arm, Up);
            var incoming = PointVelocity(velocity, spin, contact.Arm).Y;
            contact.TargetSpeed = contact.NewImpact && incoming < -BounceSpeed
                ? -Restitution * incoming : -contact.Gap / seconds;
        }

        // Solve the floor supports together. Accumulated impulses can be reduced on subsequent passes.
        for (var pass = 0; pass < 12; pass++)
        {
            for (var index = 0; index < contacts.Length; index++)
            {
                ref var contact = ref contacts[pass % 2 == 0 ? index : contacts.Length - 1 - index];
                spin = inverseInertia.Transform(momentumPerMass);
                var speed = PointVelocity(velocity, spin, contact.Arm).Y;
                var normal = Math.Max(0, contact.NormalImpulse + (contact.TargetSpeed - speed) * contact.NormalMass);
                Apply(Up * (normal - contact.NormalImpulse), contact.Arm, ref velocity, ref momentumPerMass);
                contact.NormalImpulse = normal;

                spin = inverseInertia.Transform(momentumPerMass);
                var slip = PointVelocity(velocity, spin, contact.Arm);
                slip.Y = 0;
                var tangent = contact.FrictionImpulse;
                var length = slip.Length;
                if (length > 1e-8)
                {
                    var direction = slip / length;
                    tangent -= slip / InverseMass(inverseInertia, contact.Arm, direction);
                }
                var limit = Friction * normal;
                if (tangent.LengthSquared > limit * limit) tangent *= limit / tangent.Length;
                Apply(tangent - contact.FrictionImpulse, contact.Arm, ref velocity, ref momentumPerMass);
                contact.FrictionImpulse = tangent;
            }
        }

        // A finite floor contact also resists rocking and twisting about the supported point.
        var supportedImpulse = 0d;
        foreach (var contact in contacts) supportedImpulse += contact.NormalImpulse;
        spin = inverseInertia.Transform(momentumPerMass);
        var spinSpeed = spin.Length;
        if (supportedImpulse <= 0 || spinSpeed < 1e-8) return;
        var axis = spin / spinSpeed;
        var stopImpulse = spinSpeed / Vector3D.DotProduct(axis, inverseInertia.Transform(axis));
        momentumPerMass -= axis * Math.Min(stopImpulse, RollingResistanceArm * supportedImpulse);
    }

    internal static bool IsAtRest(ReadOnlySpan<Contact> contacts, ReadOnlySpan<Vector3D> vertices,
        Vector3D velocity, Vector3D spin)
    {
        if (velocity.LengthSquared > RestSpeed * RestSpeed) return false;
        foreach (var arm in vertices)
            if (PointVelocity(velocity, spin, arm).LengthSquared > RestSpeed * RestSpeed) return false;

        // In the contact plane, the projected center of mass must lie over the supporting footprint.
        for (var i = 0; i < contacts.Length; i++)
        {
            var a = contacts[i].Arm;
            if (a.X * a.X + a.Z * a.Z <= SupportMargin * SupportMargin) return true;
            for (var j = i + 1; j < contacts.Length; j++)
            {
                var b = contacts[j].Arm;
                var edge = b - a;
                var length = Math.Sqrt(edge.X * edge.X + edge.Z * edge.Z);
                if (length <= 1e-9) continue;
                var cross = Cross(a, b);
                var along = -(a.X * edge.X + a.Z * edge.Z) / length;
                if (Math.Abs(cross) <= SupportMargin * length && along >= 0 && along <= length) return true;
                for (var k = j + 1; k < contacts.Length; k++)
                {
                    var c = contacts[k].Arm;
                    var bc = Cross(b, c);
                    var ca = Cross(c, a);
                    if ((cross > 0 && bc > 0 && ca > 0) || (cross < 0 && bc < 0 && ca < 0)) return true;
                }
            }
        }
        return false;
    }

    internal static Vector3D PointVelocity(Vector3D velocity, Vector3D spin, Vector3D arm) =>
        velocity + Vector3D.CrossProduct(spin, arm);

    private static double Cross(Vector3D a, Vector3D b) => a.X * b.Z - a.Z * b.X;

    private static double InverseMass(Matrix3D inverseInertia, Vector3D arm, Vector3D direction)
    {
        var lever = Vector3D.CrossProduct(arm, direction);
        return 1 + Vector3D.DotProduct(lever, inverseInertia.Transform(lever));
    }

    private static void Apply(Vector3D impulse, Vector3D arm, ref Vector3D velocity, ref Vector3D momentumPerMass)
    {
        velocity += impulse;
        momentumPerMass += Vector3D.CrossProduct(arm, impulse);
    }
}
