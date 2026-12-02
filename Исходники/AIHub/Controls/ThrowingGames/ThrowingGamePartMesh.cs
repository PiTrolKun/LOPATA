using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace AIHub.Controls.ThrowingGames;

internal static class ThrowingGamePartMesh
{
    private const double Half = .5;
    private const int Slices = 32;
    private static readonly Rect WholeImage = new(0, 0, 1, 1);
    private static readonly Point[] QuadCoordinates = [new(0, 1), new(1, 1), new(1, 0), new(0, 0)];
    private static readonly Point[] StripCoordinates = [new(0, 1), new(0, 0), new(1, 0), new(1, 1)];
    private static readonly MeshGeometry3D Box = CreateBox(false);
    private static readonly MeshGeometry3D BoxPerFace = CreateBox(true);
    private static readonly MeshGeometry3D Sphere = CreateSphere();
    private static readonly MeshGeometry3D Cylinder = CreateCylinder();
    private static readonly MeshGeometry3D Wedge = CreateWedge(false);
    private static readonly MeshGeometry3D WedgePerFace = CreateWedge(true);

    internal static MeshGeometry3D Geometry(ThrowingGamePartShape shape, bool perFace = false) => shape switch
    {
        ThrowingGamePartShape.Box => perFace ? BoxPerFace : Box,
        ThrowingGamePartShape.Sphere => Sphere,
        ThrowingGamePartShape.Cylinder => Cylinder,
        ThrowingGamePartShape.Wedge => perFace ? WedgePerFace : Wedge,
        _ => throw new ArgumentOutOfRangeException(nameof(shape))
    };

    internal static Matrix3D Transform(ThrowingGamePartPrimitive primitive) => ThrowingGamePartSizing.Transform(primitive);

    private static MeshGeometry3D CreateBox(bool perFace)
    {
        var mesh = new MeshGeometry3D();
        var a = new Point3D(-Half, -Half, Half);
        var b = new Point3D(Half, -Half, Half);
        var c = new Point3D(Half, Half, Half);
        var d = new Point3D(-Half, Half, Half);
        var e = new Point3D(-Half, -Half, -Half);
        var f = new Point3D(Half, -Half, -Half);
        var g = new Point3D(Half, Half, -Half);
        var h = new Point3D(-Half, Half, -Half);

        // Wrap the upright faces around a horizontal strip with the caps joined to the front.
        QuadFace(mesh, Tile(0, 1), e, a, d, h);
        QuadFace(mesh, Tile(1, 1), a, b, c, d);
        QuadFace(mesh, Tile(2, 1), b, f, g, c);
        QuadFace(mesh, Tile(3, 1), f, e, h, g);
        QuadFace(mesh, Tile(1, 0), d, c, g, h);
        QuadFace(mesh, Tile(1, 2), e, f, b, a);
        mesh.Freeze();
        return mesh;

        Rect Tile(int column, int row) => perFace ? WholeImage : new(column / 4d, row / 3d, .25, 1d / 3);
    }

    private static MeshGeometry3D CreateWedge(bool perFace)
    {
        var mesh = new MeshGeometry3D();
        var a = new Point3D(-Half, -Half, Half);
        var b = new Point3D(Half, -Half, Half);
        var c = new Point3D(Half, Half, Half);
        var d = new Point3D(-Half, -Half, -Half);
        var e = new Point3D(Half, -Half, -Half);
        var f = new Point3D(Half, Half, -Half);

        if (perFace)
        {
            Face(mesh, WholeImage, [new(0, 1), new(1, 1), new(1, 0)], a, b, c);
            Face(mesh, WholeImage, [new(0, 1), new(1, 1), new(0, 0)], e, d, f);
            QuadFace(mesh, WholeImage, d, e, b, a);
            QuadFace(mesh, WholeImage, b, e, f, c);
            QuadFace(mesh, WholeImage, a, c, f, d);
        }
        else
        {
            // Unroll the long faces in a strip and join both triangular ends along the base face.
            Face(mesh, new(0, 1d / 3, 1d / 3, 1d / 3), StripCoordinates, a, d, e, b);
            Face(mesh, new(1d / 3, 1d / 3, 1d / 3, 1d / 3), StripCoordinates, b, e, f, c);
            Face(mesh, new(2d / 3, 1d / 3, 1d / 3, 1d / 3), StripCoordinates, c, f, d, a);
            Face(mesh, new(0, 2d / 3, 1d / 3, 1d / 3), [new(0, 0), new(1, 0), new(1, 1)], a, b, c);
            Face(mesh, new(0, 0, 1d / 3, 1d / 3), [new(0, 1), new(1, 0), new(1, 1)], d, f, e);
        }
        mesh.Freeze();
        return mesh;
    }

    private static MeshGeometry3D CreateSphere()
    {
        const int bands = 20;
        const int stride = Slices + 1;
        var mesh = new MeshGeometry3D();
        for (var band = 0; band <= bands; band++)
        {
            var latitude = band * Math.PI / bands;
            var radius = Math.Sin(latitude);
            for (var slice = 0; slice <= Slices; slice++)
            {
                var (sin, cos) = Ring(slice);
                var normal = new Vector3D(radius * sin, Math.Cos(latitude), radius * cos);
                Vertex(mesh, (Point3D)(Half * normal), normal, new((double)slice / Slices, (double)band / bands));
                if (band == bands || slice == Slices) continue;

                var current = band * stride + slice;
                if (band < bands - 1) Triangle(mesh, current, current + stride, current + stride + 1);
                if (band > 0) Triangle(mesh, current, current + stride + 1, current + 1);
            }
        }
        mesh.Freeze();
        return mesh;
    }

    private static MeshGeometry3D CreateCylinder()
    {
        var mesh = new MeshGeometry3D();
        const double sideBottom = 2d / 3;
        for (var slice = 0; slice <= Slices; slice++)
        {
            var (sin, cos) = Ring(slice);
            var normal = new Vector3D(sin, 0, cos);
            var u = (double)slice / Slices;
            Vertex(mesh, new(Half * sin, -Half, Half * cos), normal, new(u, sideBottom));
            Vertex(mesh, new(Half * sin, Half, Half * cos), normal, new(u, 0));
            if (slice == Slices) continue;

            var current = 2 * slice;
            var next = current + 2;
            Triangle(mesh, current, next, next + 1);
            Triangle(mesh, current, next + 1, current + 1);
        }

        AddCap(-1);
        AddCap(1);
        mesh.Freeze();
        return mesh;

        void AddCap(int sign)
        {
            var center = mesh.Positions.Count;
            var normal = new Vector3D(0, sign, 0);
            var centerU = sign > 0 ? .25 : .75;
            const double centerV = 5d / 6;
            const double diameter = 1d / 3;
            Vertex(mesh, new(0, sign * Half, 0), normal, new(centerU, centerV));
            for (var slice = 0; slice < Slices; slice++)
            {
                var source = mesh.Positions[2 * slice];
                Vertex(mesh, new(source.X, sign * Half, source.Z), normal,
                    new(centerU + source.X * diameter, centerV + sign * source.Z * diameter));
                var current = center + 1 + slice;
                var next = center + 1 + (slice + 1) % Slices;
                if (sign > 0) Triangle(mesh, center, current, next);
                else Triangle(mesh, center, next, current);
            }
        }
    }

    private static (double Sin, double Cos) Ring(int slice)
    {
        // Place both coincident seam vertices at the back, with independent U values of zero and one.
        var index = (slice + Slices / 2) % Slices;
        return Math.SinCos(2 * Math.PI * index / Slices);
    }

    private static void QuadFace(MeshGeometry3D mesh, Rect tile, Point3D a, Point3D b, Point3D c, Point3D d) =>
        Face(mesh, tile, QuadCoordinates, a, b, c, d);

    private static void Face(MeshGeometry3D mesh, Rect tile, Point[] coordinates, params Point3D[] points)
    {
        var offset = mesh.Positions.Count;
        var normal = Vector3D.CrossProduct(points[1] - points[0], points[2] - points[0]);
        normal.Normalize();
        for (var index = 0; index < points.Length; index++)
        {
            var uv = coordinates[index];
            Vertex(mesh, points[index], normal, new(tile.X + uv.X * tile.Width, tile.Y + uv.Y * tile.Height));
        }
        for (var index = 1; index < points.Length - 1; index++)
            Triangle(mesh, offset, offset + index, offset + index + 1);
    }

    private static void Vertex(MeshGeometry3D mesh, Point3D point, Vector3D normal, Point uv)
    {
        mesh.Positions.Add(point);
        mesh.Normals.Add(normal);
        mesh.TextureCoordinates.Add(uv);
    }

    internal static void Triangle(MeshGeometry3D mesh, int a, int b, int c)
    {
        mesh.TriangleIndices.Add(a);
        mesh.TriangleIndices.Add(b);
        mesh.TriangleIndices.Add(c);
    }
}
