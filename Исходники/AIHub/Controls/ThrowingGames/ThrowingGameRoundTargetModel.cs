using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Brushes = System.Windows.Media.Brushes;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal static class ThrowingGameRoundTargetModel
{
    private const int Segments = 96;
    private static readonly Rect FaceUv = new(0, 0, 1, 1);
    private static readonly MeshGeometry3D Front = Disk(.5, true);
    private static readonly MeshGeometry3D Back = Disk(-.5, false);
    private static readonly MeshGeometry3D Rim = CylinderWall();
    private static readonly Material RingFace = FaceMaterial(null, false, 1, 0, 0);
    private static readonly Material RimMaterial = ThrowingGameLauncherRig.Surface(102, 74, 49, 12);
    private static readonly Material BackMaterial = ThrowingGameLauncherRig.Surface(81, 60, 43, 9);

    internal static Model3DGroup Create(Point3D center, Vector3D frontNormal, double radius, double thickness,
        BitmapSource? image = null, bool stretch = false, double zoom = 1, double offsetX = 0, double offsetY = 0)
    {
        frontNormal.Normalize();
        var up = Math.Abs(frontNormal.Y) < .99 ? new Vector3D(0, 1, 0) : new Vector3D(0, 0, -1);
        var right = Vector3D.CrossProduct(up, frontNormal);
        right.Normalize();
        up = Vector3D.CrossProduct(frontNormal, right) * radius;
        right *= radius;
        var depth = frontNormal * thickness;
        var matrix = new Matrix3D(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0,
            depth.X, depth.Y, depth.Z, 0, center.X, center.Y, center.Z, 1);

        var face = image is null ? RingFace : FaceMaterial(image, stretch, zoom, offsetX, offsetY);
        var model = new Model3DGroup
        {
            Transform = new MatrixTransform3D(matrix),
            Children =
            {
                new GeometryModel3D(Rim, RimMaterial),
                new GeometryModel3D(Back, BackMaterial),
                new GeometryModel3D(Front, face)
            }
        };
        model.Freeze();
        return model;
    }

    private static Material FaceMaterial(BitmapSource? image, bool stretch, double zoom, double offsetX, double offsetY)
    {
        var draw = new DrawingGroup();
        using (var context = draw.Open())
        {
            context.DrawRectangle(Brushes.FloralWhite, null, FaceUv);
            if (image is { } source)
            {
                if (!source.IsFrozen) source = (BitmapSource)source.GetCurrentValueAsFrozen();
                var aspect = (double)source.PixelWidth / source.PixelHeight;
                var width = zoom * (stretch ? 1 : Math.Max(1, aspect));
                var height = zoom * (stretch ? 1 : Math.Max(1, 1 / aspect));
                // Pan over available overscan so the entire disc remains painted.
                var x = (1 - width) * (1 - Math.Clamp(offsetX, -1, 1)) / 2;
                var y = (1 - height) * (1 - Math.Clamp(offsetY, -1, 1)) / 2;
                context.PushClip(new RectangleGeometry(FaceUv));
                context.DrawImage(source, new Rect(x, y, width, height));
                context.Pop();
            }
            else
            {
                var center = new Point(.5, .5);
                context.DrawEllipse(Brushes.SlateGray, null, center, .478, .478);
                context.DrawEllipse(Brushes.WhiteSmoke, null, center, .464, .464);
                context.DrawEllipse(Brushes.Black, null, center, .374, .374);
                context.DrawEllipse(Brushes.SteelBlue, null, center, .281, .281);
                context.DrawEllipse(Brushes.Firebrick, null, center, .190, .190);
                context.DrawEllipse(Brushes.Goldenrod, null, center, .102, .102);
                context.DrawEllipse(Brushes.Gold, null, center, .046, .046);
            }
        }

        var brush = new DrawingBrush(draw)
        {
            Stretch = Stretch.Fill,
            Viewbox = FaceUv, ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = FaceUv, ViewportUnits = BrushMappingMode.Absolute
        };
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }

    private static MeshGeometry3D Disk(double depth, bool front)
    {
        var surface = new MeshGeometry3D();
        var normal = new Vector3D(0, 0, front ? 1 : -1);
        surface.Positions.Add(new(0, 0, depth));
        surface.Normals.Add(normal);
        surface.TextureCoordinates.Add(new(.5, .5));
        for (var index = 0; index < Segments; index++)
        {
            var (sin, cos) = Math.SinCos(index * Math.Tau / Segments);
            surface.Positions.Add(new(cos, sin, depth));
            surface.Normals.Add(normal);
            surface.TextureCoordinates.Add(new(.5 + .5 * cos, .5 - .5 * sin));

            var current = 1 + index;
            var next = 1 + (index + 1) % Segments;
            Triangle(surface, 0, front ? current : next, front ? next : current);
        }
        surface.Freeze();
        return surface;
    }

    private static MeshGeometry3D CylinderWall()
    {
        var wall = new MeshGeometry3D();
        for (var index = 0; index < Segments; index++)
        {
            var (sin, cos) = Math.SinCos(index * Math.Tau / Segments);
            wall.Positions.Add(new(cos, sin, -.5));
            wall.Positions.Add(new(cos, sin, .5));
            wall.Normals.Add(new(cos, sin, 0));
            wall.Normals.Add(new(cos, sin, 0));

            var current = 2 * index;
            var next = 2 * ((index + 1) % Segments);
            Triangle(wall, current, next, next + 1);
            Triangle(wall, current, next + 1, current + 1);
        }
        wall.Freeze();
        return wall;
    }

    private static void Triangle(MeshGeometry3D mesh, int a, int b, int c)
    {
        mesh.TriangleIndices.Add(a);
        mesh.TriangleIndices.Add(b);
        mesh.TriangleIndices.Add(c);
    }
}
