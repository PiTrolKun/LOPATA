using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameCannonArtwork
{
    private static readonly Material Black = Finish(23, 28, 37, 1.65);
    private static readonly Material Steel = Finish(70, 83, 101, 1.53);
    private static readonly Material Gold = Finish(187, 111, 32, 1.65);
    private static readonly Material Gilt = Finish(240, 181, 67, 1.42);
    private static readonly Material Oak = Finish(99, 50, 33, 1.48);
    private static readonly Material OakEdge = Finish(154, 87, 47, 1.41);
    private static readonly Material Bore = ThrowingGameLauncherRig.Surface(13, 16, 22, 1);
    private readonly List<(GeometryModel3D Shape, Material Black, Material Gold)> _painted = [];

    internal ThrowingGameCannonArtwork(double length, double height, double opening)
    {
        BuildStand(length, height);
        var skin = new (double X, double R)[]
        {
            (0, .139), (.035, .160), (.085, .162), (.14, .150), (.32, .139),
            (.64, .117), (.79, .124), (.90, .140), (.95, .167), (.985, .168), (1, .154)
        };
        Paint(Barrel, Profile(length, skin), Black, Gold);
        Paint(Barrel, Profile(length, [(0, opening / length), (0, skin[0].R)]), Steel, Gilt);
        Paint(Barrel, Profile(length, [(1, skin[^1].R), (1, opening / length)]), Steel, Gilt);
        Barrel.Children.Add(ThrowingGameProjectileModel.Surface(Profile(length, [(0, opening / length), (1, opening / length)]), Bore));
        Collar(.10, .061, .165);
        Collar(.32, .042, .147);
        Collar(.67, .045, .129);
        Collar(.87, .044, .145);
        Collar(.964, .032, .177);

        void Collar(double start, double width, double radius)
        {
            Paint(Barrel, Profile(length, [(start, radius - .012), (start + width * .23, radius),
                (start + width * .77, radius), (start + width, radius - .010)]), Steel, Gilt);
        }
    }

    internal Model3DGroup Carriage { get; } = new();
    internal Model3DGroup Barrel { get; } = new();

    internal void SetStyle(ThrowingGameCannonStyle style)
    {
        foreach (var (shape, black, gold) in _painted)
            shape.Material = shape.BackMaterial = style == ThrowingGameCannonStyle.Gold ? gold : black;
    }

    private void BuildStand(double length, double height)
    {
        var step = new (double X, double Y)[] { (-.50, .04), (.45, .04), (.55, .28), (.25, .48),
            (.10, .95), (-.12, .95), (-.34, .68), (-.52, .31) };
        foreach (var sign in new[] { -1d, 1d })
        {
            var z = sign * .27 * length;
            Carriage.Children.Add(ThrowingGameProjectileModel.Surface(Plate(step, length, height, z, .102 * length), Oak));
            Carriage.Children.Add(ThrowingGameProjectileModel.Surface(Plate(
                [(-.55, .01), (.48, .01), (.55, .19), (-.59, .19)], length, height, z, .15 * length), OakEdge));
            var faceZ = z + sign * .06 * length;
            var cheek = Plate([(-.34, .23), (.30, .23), (.37, .35), (.17, .50), (-.28, .50), (-.42, .37)],
                length, height, faceZ, .026 * length);
            Paint(Carriage, cheek, Steel, Gilt);
            var pivot = new Point3D(0, height * .78, faceZ + sign * .021 * length);
            Medallion(pivot, sign, .12, Steel, Gilt);
            Medallion(pivot + new Vector3D(0, 0, sign * .022 * length), sign, .057, Black, Gold);
            foreach (var position in new[] { -.31, .26 })
                Medallion(new(position * length, height * .36, faceZ + sign * .020 * length), sign, .024, Gilt, Gilt);

            var skid = new Point3D(-.13 * length, .155 * length, faceZ + sign * .052 * length);
            Medallion(skid, sign, .155, Black, Gold);
            Medallion(skid + new Vector3D(0, 0, sign * .019 * length), sign, .123, OakEdge, OakEdge);
            Medallion(skid + new Vector3D(0, 0, sign * .034 * length), sign, .058, Steel, Gilt);
            for (var index = 0; index < 6; index++)
            {
                var angle = Math.PI * index / 3;
                var decoration = skid + new Vector3D(Math.Cos(angle) * .096 * length, Math.Sin(angle) * .096 * length,
                    sign * .034 * length);
                Medallion(decoration, sign, .017, Steel, Gilt);
            }
        }
        Carriage.Children.Add(ThrowingGameProjectileModel.Surface(Plate(
            [(-.47, .12), (.42, .12), (.42, .26), (-.47, .26)], length, height, 0, .46 * length), Oak));

        void Medallion(Point3D center, double side, double radius, Material dark, Material gold)
        {
            var mesh = Profile(length, [(0, .0), (0, radius * .85), (.012, radius),
                (.025, radius * .94), (.034, radius * .67), (.034, .0)]);
            var model = Paint(Carriage, mesh, dark, gold);
            var pose = Matrix3D.Identity;
            pose.Rotate(new Quaternion(new(0, 1, 0), -side * 90));
            pose.Translate((Vector3D)center);
            model.Transform = new MatrixTransform3D(pose);
        }
    }

    private GeometryModel3D Paint(Model3DGroup group, MeshGeometry3D mesh, Material black, Material gold)
    {
        var shape = ThrowingGameProjectileModel.Surface(mesh, black);
        group.Children.Add(shape);
        _painted.Add((shape, black, gold));
        return shape;
    }

    private static MeshGeometry3D Profile(double length, (double X, double R)[] rings)
    {
        const int sides = 28;
        var mesh = new MeshGeometry3D();
        var count = rings.Length;
        for (var side = 0; side <= sides; side++)
        {
            var t = (double)side / sides;
            var theta = t * Math.PI * 2;
            foreach (var (x, radius) in rings)
            {
                mesh.Positions.Add(new(x * length, Math.Cos(theta) * radius * length, Math.Sin(theta) * radius * length));
                mesh.TextureCoordinates.Add(new(Math.Clamp(x, 0, 1), t));
            }
            if (side == 0) continue;
            for (var ring = 0; ring < count - 1; ring++)
            {
                var a = (side - 1) * count + ring;
                var b = side * count + ring;
                Triangle(mesh, a, b, b + 1);
                Triangle(mesh, a, b + 1, a + 1);
            }
        }
        mesh.Freeze();
        return mesh;
    }

    private static MeshGeometry3D Plate((double X, double Y)[] outline, double length, double height, double z, double depth)
    {
        var mesh = new MeshGeometry3D();
        var count = outline.Length;
        foreach (var side in new[] { -.5, .5 })
        foreach (var (x, y) in outline)
        {
            mesh.Positions.Add(new(x * length, y * height, z + side * depth));
            mesh.TextureCoordinates.Add(new(Math.Clamp(x + .5, 0, 1), .5 - y * .44));
        }
        for (var index = 1; index < count - 1; index++)
        {
            Triangle(mesh, 0, index + 1, index);
            Triangle(mesh, count, count + index, count + index + 1);
        }
        for (var index = 0; index < count; index++)
        {
            var next = (index + 1) % count;
            Triangle(mesh, index, next, next + count);
            Triangle(mesh, index, next + count, index + count);
        }
        mesh.Freeze();
        return mesh;
    }

    private static void Triangle(MeshGeometry3D mesh, int a, int b, int c)
    {
        mesh.TriangleIndices.Add(a);
        mesh.TriangleIndices.Add(b);
        mesh.TriangleIndices.Add(c);
    }

    private static Material Finish(byte r, byte g, byte b, double sheen)
    {
        Color Shade(double factor) => Color.FromRgb((byte)Math.Min(255, r * factor),
            (byte)Math.Min(255, g * factor), (byte)Math.Min(255, b * factor));
        var brush = new LinearGradientBrush(new GradientStopCollection
        {
            new(Shade(sheen), 0), new(Shade(sheen * .92), .095), new(Shade(1), .23),
            new(Shade(.51), .50), new(Shade(.88), .76), new(Shade(sheen), 1)
        }, new Point(0, 0), new Point(0, 1));
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }
}
