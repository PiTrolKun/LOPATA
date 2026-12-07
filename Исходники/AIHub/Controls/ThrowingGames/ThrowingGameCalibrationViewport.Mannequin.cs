using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationViewport
{
    internal static Model3DGroup MannequinModel => Mannequin;

    internal static Matrix3D MannequinAt(Point3D anchor, double height, Matrix3D rotation)
    {
        var bounds = Mannequin.Bounds;
        var scale = height / bounds.SizeY;
        var transform = Matrix3D.Identity;
        transform.Translate(new(0, -bounds.Y, 0));
        transform.Scale(new(scale, scale, scale));
        transform.Append(rotation);
        transform.Translate((Vector3D)anchor);
        return transform;
    }

    private static Model3DGroup CreateMannequin()
    {
        var body = new Model3DGroup();
        Add(body, new(0, .97, 0), new(.185, .14, .105), MidShell);
        Add(body, new(0, 1.16, 0), new(.14, .20, .092), Joints);
        Add(body, new(0, 1.275, 0), new(.226, .209, .124), WhiteShell);
        Add(body, new(0, 1.424, 0), new(.077, .105, .074), Joints);
        Add(body, new(0, 1.618, .006), new(.109, .17, .107), WhiteShell);
        Add(body, new(0, 1.65, .092), new(.088, .049, .036), Joints);
        Add(body, new(0, 1.662, .123), new(.055, .009, .006), Amber);
        Add(body, new(0, 1.317, .118), new(.065, .027, .014), Amber);
        Add(body, new(0, 1.225, -.121), new(.051, .13, .016), MidShell);
        foreach (var side in new[] { -1, 1 })
        {
            var hip = new Point3D(side * .102, .958, 0);
            var knee = new Point3D(side * .128, .515, .017);
            var ankle = new Point3D(side * .142, .096, -.015);
            AddLink(body, hip, knee, .085, .094, WhiteShell);
            Add(body, knee, new(.068, .069, .071), Joints);
            AddLink(body, knee, ankle, .061, .066, MidShell);
            Add(body, new(side * .144, .049, .047), new(.072, .049, .134), WhiteShell);
            Add(body, new(side * .144, .025, .100), new(.074, .02, .071), Amber);

            var shoulder = new Point3D(side * .226, 1.374, -.001);
            var elbow = new Point3D(side * .308, 1.101, .017);
            var wrist = new Point3D(side * .338, .891, .048);
            Add(body, shoulder, new(.081, .084, .081), MidShell);
            AddLink(body, shoulder, elbow, .068, .069, WhiteShell);
            Add(body, elbow, new(.043, .047, .045), Joints);
            AddLink(body, elbow, wrist, .052, .052, MidShell);
            Add(body, new(side * .346, .845, .05), new(.039, .071, .038), WhiteShell);
        }
        body.Freeze();
        return body;
    }

    private static void AddLink(Model3DGroup target, Point3D start, Point3D end, double width, double depth, Material material)
    {
        var direction = end - start;
        var center = start + direction * .5;
        var radii = new Vector3D(width, direction.Length * .58, depth);
        Add(target, center, radii, material, ThrowingGameCalibrationProjection.AlignUp(direction));
    }

    private static void Add(Model3DGroup target, Point3D center, Vector3D radii, Material material, Quaternion? orientation = null)
    {
        var transform = Matrix3D.Identity;
        transform.Scale(radii);
        if (orientation is { } rotation) transform.Rotate(rotation);
        transform.Translate(new Vector3D(center.X, center.Y, center.Z));
        target.Children.Add(new GeometryModel3D(Sphere, material) { Transform = new MatrixTransform3D(transform) });
    }

    internal static MeshGeometry3D CreateSphere(bool textured = false)
    {
        var bands = textured ? 36 : 12;
        var slices = textured ? 48 : 16;
        var columns = textured ? slices + 1 : slices;
        var geometry = new MeshGeometry3D();
        for (var band = 0; band <= bands; band++)
        {
            var latitude = band * Math.PI / bands;
            var radius = Math.Sin(latitude);
            for (var slice = 0; slice < columns; slice++)
            {
                var longitude = slice * 2 * Math.PI / slices;
                var x = Math.Sin(longitude) * radius;
                var y = Math.Cos(latitude);
                var z = Math.Cos(longitude) * radius;
                geometry.Positions.Add(new Point3D(x, y, z));
                geometry.Normals.Add(new Vector3D(x, y, z));
                // Duplicate the texture seam so no triangle interpolates from U=1 back to U=0.
                if (textured) geometry.TextureCoordinates.Add(new System.Windows.Point(slice / (double)slices, band / (double)bands));
                if (band == bands || slice == slices) continue;
                var current = band * columns + slice;
                var next = band * columns + (slice + 1) % columns;
                if (band != bands - 1) Triangle(current, current + columns, next + columns);
                if (band != 0) Triangle(current, next + columns, next);
            }
        }
        geometry.Freeze();
        return geometry;

        void Triangle(int first, int second, int third)
        {
            geometry.TriangleIndices.Add(first);
            geometry.TriangleIndices.Add(second);
            geometry.TriangleIndices.Add(third);
        }
    }

    private static MaterialGroup Shell(byte red, byte green, byte blue)
    {
        var material = new MaterialGroup();
        material.Children.Add(new DiffuseMaterial(FrozenBrush(Color.FromRgb(red, green, blue))));
        material.Children.Add(new SpecularMaterial(FrozenBrush(Color.FromArgb(96, 243, 247, 252)), 32));
        material.Freeze();
        return material;
    }

    private static Brush FrozenBrush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Pen FrozenPen(Color color, double thickness)
    {
        var pen = new Pen(FrozenBrush(color), thickness);
        pen.Freeze();
        return pen;
    }
}
