using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationViewport
{
    private MannequinCollider? _mannequinCollider;

    internal ThrowingGameTrialContact? ContactMannequin(Point3D center, double radius, Point3D anchor,
        ThrowingGameCalibrationPose pose, double worldScale, bool side, bool useSideDepth = false)
    {
        if (!(radius > 0) || !double.IsFinite(radius) || !(worldScale > 0) || !double.IsFinite(worldScale)) return null;
        var shape = new MannequinShape(anchor, pose, worldScale, side, side && !useSideDepth,
            side ? _sceneCamera : Matrix3D.Identity);
        if (_mannequinCollider is null || _mannequinCollider.Shape != shape) _mannequinCollider = new(shape);
        if (shape.PlanarSide) center.Z = 0;
        return _mannequinCollider.Contact(center, radius);
    }

    private readonly record struct MannequinShape(Point3D Anchor, ThrowingGameCalibrationPose Pose, double Scale, bool Side,
        bool PlanarSide, Matrix3D Camera);

    private sealed class MannequinCollider
    {
        private readonly Part[] _parts;

        internal MannequinCollider(MannequinShape shape)
        {
            Shape = shape;
            var mannequinToWorld = shape.Side
                ? ThrowingGameCalibrationProjection.ObjectRotation(shape.Pose)
                : ThrowingGameCalibrationProjection.MannequinRotation(shape.Pose);
            mannequinToWorld.Append(shape.Camera);
            mannequinToWorld.Scale(new(shape.Scale, shape.Scale, shape.Scale));
            mannequinToWorld.Translate((Vector3D)shape.Anchor);
            _parts = Mannequin.Children.OfType<GeometryModel3D>().Select(model =>
            {
                var transform = model.Transform.Value;
                transform.Append(mannequinToWorld);
                return new Part(transform, shape.PlanarSide);
            }).ToArray();
        }

        internal MannequinShape Shape { get; }

        internal ThrowingGameTrialContact? Contact(Point3D center, double radius)
        {
            ThrowingGameTrialContact? strongest = null;
            foreach (var part in _parts)
            {
                var offset = center - part.Center;
                var reach = part.MaximumRadius + radius;
                if (offset.LengthSquared > reach * reach) continue;
                if (part.Contact(offset, radius) is not { } contact) continue;
                if (strongest is null || contact.Depth > strongest.Value.Depth) strongest = contact;
            }
            return strongest;
        }
    }

    private readonly record struct Axis(Vector3D Direction, double RadiusSquared)
    {
        internal static Axis FromVector(Vector3D vector)
        {
            var square = vector.LengthSquared;
            vector.Normalize();
            return new(vector, square);
        }
    }

    private sealed class Part
    {
        private readonly Axis[] _axes;
        private readonly int _smallestAxis;

        internal Part(Matrix3D transform, bool side)
        {
            Center = transform.Transform(new Point3D());
            if (side)
            {
                Center = new(Center.X, Center.Y, 0);
                _axes = ProjectAxes(transform);
            }
            else
            {
                _axes =
                [
                    Axis.FromVector(transform.Transform(new Vector3D(1, 0, 0))),
                    Axis.FromVector(transform.Transform(new Vector3D(0, 1, 0))),
                    Axis.FromVector(transform.Transform(new Vector3D(0, 0, 1)))
                ];
            }
            for (var index = 1; index < _axes.Length; index++)
            {
                if (_axes[index].RadiusSquared < _axes[_smallestAxis].RadiusSquared) _smallestAxis = index;
            }
            MaximumRadius = Math.Sqrt(_axes.Max(axis => axis.RadiusSquared));
        }

        internal Point3D Center { get; }
        internal double MaximumRadius { get; }

        internal ThrowingGameTrialContact? Contact(Vector3D offset, double radius)
        {
            Span<double> coordinates = stackalloc double[3];
            for (var index = 0; index < _axes.Length; index++)
                coordinates[index] = Vector3D.DotProduct(offset, _axes[index].Direction);

            // The closest point has components p[i] * r[i]^2 / (r[i]^2 + lambda).
            // Solve the ellipsoid equation for lambda, with separate brackets inside and outside.
            var inside = Score(coordinates, 0) < 1;
            var smallestSquared = _axes[_smallestAxis].RadiusSquared;
            var low = inside ? -smallestSquared : 0;
            var high = inside ? 0 : MaximumRadius * offset.Length;
            var boundaryScore = inside ? Score(coordinates, low) : double.PositiveInfinity;
            var atSmallestAxis = inside && boundaryScore <= 1;
            if (!atSmallestAxis)
            {
                for (var step = 0; step < 36; step++)
                {
                    var middle = (low + high) * .5;
                    if (Score(coordinates, middle) > 1) low = middle;
                    else high = middle;
                }
            }

            var closest = new Vector3D();
            var gradient = new Vector3D();
            var lambda = atSmallestAxis ? low : (low + high) * .5;
            for (var index = 0; index < _axes.Length; index++)
            {
                var axis = _axes[index];
                var denominator = axis.RadiusSquared + lambda;
                var component = denominator > 0 ? coordinates[index] * axis.RadiusSquared / denominator : 0;
                if (atSmallestAxis && index == _smallestAxis)
                {
                    component = Math.CopySign(Math.Sqrt(Math.Max(0, 1 - boundaryScore) * smallestSquared), coordinates[index]);
                }
                closest += component * axis.Direction;
                gradient += (component / axis.RadiusSquared) * axis.Direction;
            }

            var outward = inside ? closest - offset : offset - closest;
            var distance = outward.Length;
            var depth = inside ? radius + distance : radius - distance;
            if (!(depth > 0)) return null;
            if (distance <= MaximumRadius * 1e-10) outward = gradient;
            outward.Normalize();
            return new(outward, depth);
        }

        private double Score(ReadOnlySpan<double> coordinates, double lambda)
        {
            var sum = 0d;
            for (var index = 0; index < _axes.Length; index++)
            {
                var square = _axes[index].RadiusSquared;
                var denominator = square + lambda;
                if (denominator <= 0)
                {
                    if (Math.Abs(coordinates[index]) > Math.Sqrt(square) * 1e-10) return double.PositiveInfinity;
                    continue;
                }
                var ratio = coordinates[index] / denominator;
                sum += ratio * ratio * square;
            }
            return sum;
        }

        private static Axis[] ProjectAxes(Matrix3D transform)
        {
            // Diagonalize the XY part of the ellipsoid's shape matrix to get its projected ellipse.
            var x = new Vector3D(transform.M11, transform.M21, transform.M31);
            var y = new Vector3D(transform.M12, transform.M22, transform.M32);
            var xx = x.LengthSquared;
            var yy = y.LengthSquared;
            var xy = Vector3D.DotProduct(x, y);
            var (sine, cosine) = Math.SinCos(Math.Atan2(2 * xy, xx - yy) * .5);
            var major = cosine * x + sine * y;
            var minor = -sine * x + cosine * y;
            return
            [
                new(new Vector3D(cosine, sine, 0), major.LengthSquared),
                new(new Vector3D(-sine, cosine, 0), minor.LengthSquared)
            ];
        }
    }
}
