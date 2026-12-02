using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameStandPhysics
{
    internal static ThrowingGameStandInstance? TryPlaceSide(ThrowingGameCannon scene,
        ThrowingGameStandPart placement, ThrowingGamePart part)
    {
        if (!placement.IsValid || placement.U < scene.Left || placement.U > scene.Right
            || scene.Surface.SideAssembly?.Ground is not { } ground) return null;
        var surface = scene.Surface;
        var (back, front) = ThrowingGameSideStand.FloorDepth(surface);
        var footing = new Point3D((placement.U - .5) * surface.SpanX, (.5 - ground.At(placement.U)) * surface.SpanV,
            back + (front - back) * placement.V);
        if (!surface.Metric)
        {
            var scale = scene.ShovelLength / ThrowingGameLauncherAnimation.ShovelLength;
            part = part with { Primitives = [.. part.Primitives.Select(shape => shape with
            {
                SizeX = shape.SizeX * scale, SizeY = shape.SizeY * scale, SizeZ = shape.SizeZ * scale,
                X = shape.X * scale, Y = shape.Y * scale, Z = shape.Z * scale
            })] };
        }
        return PlaceAt(placement, part, footing, shapes => SideFloorContact(surface, ground, shapes, GroundClearance));
    }

    internal static ThrowingGameStandTrial RunSide(ThrowingGameCannon scene, ThrowingGameRoundTarget target,
        ThrowingGameLauncherTrial flight, ThrowingGameProjectileSettings shovel,
        ThrowingGameStandInstance[] instances, int points, CancellationToken token)
    {
        var surface = scene.Surface;
        var ground = surface.SideAssembly!.Ground!;
        return Simulate(scene.ShovelLength, target, flight, shovel, instances, points, body =>
        {
            if (SideFloorContact(surface, ground, body.Colliders, 0) is { } floor) SettleOnGround(body, floor);
            Contact? collision = null;
            var radius = Math.Clamp(scene.ShovelLength * .01, .003, .008);
            foreach (var shape in body.Colliders)
            {
                // Include edge midpoints by probing from each vertex toward the shape center as well.
                var center = CenterOf(shape.Bounds);
                foreach (var vertex in shape.Vertices)
                {
                    Probe(vertex);
                    Probe(vertex + (center - vertex) * .5);
                }
            }
            if (collision is { } hit) SettleOnSurface(body, hit, hit.Normal);

            void Probe(Point3D point)
            {
                if (surface.SideObstacleContact(point, radius) is { } contact && contact.Normal.LengthSquared > .5
                    && (collision is null || contact.Depth > collision.Value.Depth))
                    collision = new(point, contact.Normal, contact.Depth);
            }
        }, token);
    }

    private static Contact? SideFloorContact(ThrowingGameCalibrationTrialSurface surface, ThrowingGameSideGround ground,
        IEnumerable<Collider> shapes, double clearance)
    {
        var (back, front) = ThrowingGameSideStand.FloorDepth(surface);
        var left = Math.Min(ground.X1, ground.X2);
        var right = Math.Max(ground.X1, ground.X2);
        var deepest = 0d;
        var total = new Vector3D();
        var count = 0;
        foreach (var shape in shapes)
            foreach (var vertex in shape.Vertices)
            {
                var u = vertex.X / surface.SpanX + .5;
                if (u < left || u > right || vertex.Z < back || vertex.Z > front) continue;
                var depth = (.5 - ground.At(u)) * surface.SpanV + clearance - vertex.Y;
                if (depth <= 1e-9 || depth < deepest - .00035) continue;
                if (depth > deepest + .00035) { total = default; count = 0; }
                deepest = Math.Max(depth, deepest);
                total += (Vector3D)vertex;
                count++;
            }
        if (count == 0) return null;
        var slope = (ground.Y2 - ground.Y1) * surface.SpanV / ((ground.X2 - ground.X1) * surface.SpanX);
        var normal = new Vector3D(slope, 1, 0);
        normal.Normalize();
        return new((Point3D)(total / count), normal, deepest);
    }
}
