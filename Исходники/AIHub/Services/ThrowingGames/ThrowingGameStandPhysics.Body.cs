using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameStandPhysics
{
    private static Contact? GroundContact(ThrowingGameLauncherScene scene, IEnumerable<Collider> shapes, double clearance)
    {
        var maximumDepth = 0d;
        var total = new Vector3D();
        var sameLevel = .00035 / scene.Scale;
        var rawClearance = clearance / scene.Scale;
        var count = 0;
        foreach (var shape in shapes)
            foreach (var vertex in shape.Vertices)
            {
                var raw = scene.WorldToScene.Transform(vertex);
                if (!scene.Mesh.TryGetHeight(raw.X, raw.Z, out var height)) continue;
                var depth = height + rawClearance - raw.Y;
                if (depth <= 1e-9 || depth < maximumDepth - sameLevel) continue;
                if (depth > maximumDepth + sameLevel)
                {
                    total = default;
                    count = 0;
                }
                maximumDepth = Math.Max(maximumDepth, depth);
                total += (Vector3D)raw;
                count++;
            }
        if (count == 0) return null;

        var point = (Point3D)(total / count);
        var stride = Math.Min(scene.Mesh.SpanX, scene.Mesh.SpanZ) / scene.Mesh.LongestSampleAxis;
        var mesh = scene.Mesh;
        var dx = mesh.TryGetHeight(point.X + stride, point.Z, out var east)
            && mesh.TryGetHeight(point.X - stride, point.Z, out var west) ? (east - west) / (2 * stride) : 0;
        var dz = mesh.TryGetHeight(point.X, point.Z + stride, out var north)
            && mesh.TryGetHeight(point.X, point.Z - stride, out var south) ? (north - south) / (2 * stride) : 0;
        var normal = scene.SceneToWorld.Transform(new Vector3D(-dx, 1, -dz));
        normal.Normalize();
        var vertical = scene.WorldToScene.Transform(Up).Y;
        return new(scene.SceneToWorld.Transform(point), vertical > 0 && normal.Y > .2 ? normal : Up,
            maximumDepth / Math.Max(1e-8, vertical));
    }

    private static void SettleOnGround(Body body, Contact contact) => SettleOnSurface(body, contact, Up);

    private static void SettleOnSurface(Body body, Contact contact, Vector3D correctionAxis)
    {
        var lift = (contact.Depth + .00015) * correctionAxis;
        body.Move(lift);
        var point = contact.Point + lift;
        var velocity = body.AtPoint(point);
        var approach = Vector3D.DotProduct(velocity, contact.Normal);
        if (approach >= 0) return;

        var impulse = -(approach < -.7 ? 1.10 : 1) * approach / body.EffectiveInverseMass(point, contact.Normal);
        body.Impulse(point, impulse * contact.Normal);
        velocity = body.AtPoint(point);
        var slide = velocity - Vector3D.DotProduct(velocity, contact.Normal) * contact.Normal;
        var length = slide.Length;
        if (length <= 1e-8) return;
        slide /= length;
        var friction = Math.Min(.42 * impulse, length / body.EffectiveInverseMass(point, slide));
        body.Impulse(point, -friction * slide);
    }

    private sealed class Body
    {
        private readonly Hull[] _hulls;
        private readonly Point3D _localCenter;
        private readonly Vector3D _inverseInertia;
        private Matrix3D _orientation;
        private Collider[]? _colliders;
        private Rect3D _bounds;
        private Point3D _center;

        internal Body(ThrowingGameStandInstance instance)
        {
            _hulls = MakePartHulls(instance.Part);
            var localBounds = Rect3D.Empty;
            foreach (var hull in _hulls)
                foreach (var vertex in hull.Vertices)
                    localBounds.Union(vertex);
            _localCenter = CenterOf(localBounds);
            _center = instance.Pose.Transform(_localCenter);
            _orientation = instance.Pose;
            _orientation.OffsetX = _orientation.OffsetY = _orientation.OffsetZ = 0;
            InverseMass = instance.Placement.Fixed ? 0 : 1 / instance.Part.MassKg;
            var x = localBounds.SizeX * localBounds.SizeX;
            var y = localBounds.SizeY * localBounds.SizeY;
            var z = localBounds.SizeZ * localBounds.SizeZ;
            var factor = 12 * InverseMass;
            _inverseInertia = new(factor / (y + z), factor / (z + x), factor / (x + y));
            Radius = Math.Sqrt(x + y + z) / 2;
        }

        internal double InverseMass { get; }
        internal double Radius { get; }
        internal bool Reached { get; set; }
        internal Vector3D Velocity { get; private set; }
        internal Vector3D Spin { get; private set; }

        internal Matrix3D Pose
        {
            get
            {
                var pose = _orientation;
                pose.Translate(_center - pose.Transform(_localCenter));
                return pose;
            }
        }

        internal Collider[] Colliders
        {
            get
            {
                if (_colliders is not null) return _colliders;
                var pose = Pose;
                _colliders = [.. _hulls.Select(hull => hull.At(pose))];
                _bounds = Rect3D.Empty;
                foreach (var collider in _colliders) _bounds.Union(collider.Bounds);
                return _colliders;
            }
        }

        internal Rect3D Bounds
        {
            get
            {
                _ = Colliders;
                return _bounds;
            }
        }

        internal Vector3D AtPoint(Point3D point) => Velocity + Vector3D.CrossProduct(Spin, point - _center);

        internal double EffectiveInverseMass(Point3D point, Vector3D direction)
        {
            var torque = Vector3D.CrossProduct(point - _center, direction);
            return InverseMass + Math.Max(0, Vector3D.DotProduct(torque, InverseInertia(torque)));
        }

        internal void Impulse(Point3D point, Vector3D force)
        {
            if (InverseMass <= 0) return;
            Velocity = Limit(Velocity + InverseMass * force, 25);
            Spin = Limit(Spin + InverseInertia(Vector3D.CrossProduct(point - _center, force)), 24);
        }

        internal void Move(Vector3D offset)
        {
            if (offset.LengthSquared == 0) return;
            _center += offset;
            _colliders = null;
        }

        internal void Advance(double time)
        {
            Velocity = Limit((Velocity - ThrowingGameLauncherSettings.Gravity * time * Up) * Math.Exp(-.12 * time), 25);
            Spin *= Math.Exp(-.28 * time);
            Move(time * Velocity);
            var angularVelocity = Spin.Length;
            if (angularVelocity <= 1e-8) return;
            _orientation.Rotate(new Quaternion(Spin / angularVelocity, time * angularVelocity * 180 / Math.PI));
            _colliders = null;
        }

        private Vector3D InverseInertia(Vector3D worldTorque)
        {
            var inverse = _orientation;
            inverse.Invert();
            var local = inverse.Transform(worldTorque);
            return _orientation.Transform(new Vector3D(
                local.X * _inverseInertia.X, local.Y * _inverseInertia.Y, local.Z * _inverseInertia.Z));
        }

        private static Vector3D Limit(Vector3D vector, double length) =>
            vector.LengthSquared > length * length ? vector * (length / vector.Length) : vector;
    }
}
