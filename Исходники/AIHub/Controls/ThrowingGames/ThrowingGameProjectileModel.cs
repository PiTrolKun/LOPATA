using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Vector = System.Windows.Vector;

namespace AIHub.Controls.ThrowingGames;

internal static class ThrowingGameProjectileModel
{
    private static readonly MeshGeometry3D Blade = Extrude(ThrowingGameProjectileGeometry.Blade);
    private static readonly MeshGeometry3D Shaft = Extrude(ThrowingGameProjectileGeometry.Shaft);
    private static readonly MeshGeometry3D Grip = Extrude(ThrowingGameProjectileGeometry.Grip);
    private static readonly MeshGeometry3D AtlasBlade = Extrude(ThrowingGameProjectileGeometry.Blade, useAtlas: true);
    private static readonly MeshGeometry3D AtlasShaft = Extrude(ThrowingGameProjectileGeometry.Shaft, useAtlas: true);
    private static readonly MeshGeometry3D AtlasGrip = Extrude(ThrowingGameProjectileGeometry.Grip, useAtlas: true);

    internal static Model3DGroup Create(BitmapSource? metal = null, BitmapSource? wood = null, bool atlas = false)
    {
        var group = new Model3DGroup
        {
            Children =
            {
                Surface(atlas ? AtlasBlade : Blade, Material(metal, Color.FromRgb(193, 224, 242))),
                Surface(atlas ? AtlasShaft : Shaft, Material(wood, Color.FromRgb(241, 161, 67))),
                Surface(atlas ? AtlasGrip : Grip, Material(wood, Color.FromRgb(151, 89, 39)))
            }
        };
        group.Freeze();
        return group;
    }

    internal static Model3DGroup Collider()
    {
        var blade = Material(null, Color.FromRgb(82, 225, 246));
        var handle = Material(null, Color.FromRgb(255, 195, 91));
        var wires = new Model3DGroup();
        foreach (var hull in ThrowingGameProjectileGeometry.Hulls)
        {
            var material = hull.Part == ThrowingGameProjectilePart.Blade ? blade : handle;
            foreach (var (a, b) in hull.Edges()) wires.Children.Add(Surface(Beam(a, b, .0025), material));
        }
        wires.Freeze();
        return wires;
    }

    internal static Model3DGroup CenterMark()
    {
        var mark = new Model3DGroup();
        var mesh = new MeshGeometry3D();
        const int rows = 12;
        const int columns = 20;
        const double radius = CenterRadius;
        for (var row = 0; row <= rows; row++)
        {
            var phi = Math.PI * row / rows;
            for (var column = 0; column <= columns; column++)
            {
                var theta = 2 * Math.PI * column / columns;
                var normal = new Vector3D(Math.Sin(phi) * Math.Cos(theta), Math.Cos(phi), Math.Sin(phi) * Math.Sin(theta));
                mesh.Positions.Add(new(radius * normal.X, radius * normal.Y, radius * normal.Z));
                mesh.Normals.Add(normal);
                if (row == rows || column == columns) continue;
                var a = row * (columns + 1) + column;
                var b = a + columns + 1;
                foreach (var vertex in new[] { a, a + 1, b, a + 1, b + 1, b })
                    mesh.TriangleIndices.Add(vertex);
            }
        }
        mesh.Freeze();
        mark.Children.Add(Surface(mesh, Material(null, Color.FromRgb(43, 118, 255))));
        mark.Freeze();
        return mark;
    }

    internal const double CenterRadius = .022;

    internal static GeometryModel3D Surface(MeshGeometry3D mesh, Material material) =>
        new(mesh, material) { BackMaterial = material };

    private static Material Material(BitmapSource? texture, Color color)
    {
        Brush brush = texture is null ? new SolidColorBrush(color) : new ImageBrush(texture);
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }

    private static MeshGeometry3D Extrude(ThrowingGameProjectileHull hull, bool useAtlas = false)
    {
        var outline = hull.Outline;
        var mesh = new MeshGeometry3D();
        var left = outline.Min(point => point.X);
        var bottom = outline.Min(point => point.Y);
        var width = outline.Max(point => point.X) - left;
        var height = outline.Max(point => point.Y) - bottom;
        var depth = hull.Thickness / 2;
        var count = outline.Length;
        var counterclockwise = Vector.CrossProduct(outline[1] - outline[0], outline[2] - outline[0]) > 0;
        var atlas = useAtlas ? ThrowingGameProjectileAtlas.For(hull) : null;
        foreach (var z in new[] { depth, -depth })
        {
            var offset = mesh.Positions.Count;
            foreach (var p in outline)
                Add(new(p.X, p.Y, z), atlas?.Face(p, back: z < 0) ?? new((p.X - left) / width, 1 - (p.Y - bottom) / height));
            for (var index = 1; index < count - 1; index++)
                Triangle(offset, offset + index, offset + index + 1, reverse: counterclockwise == (z < 0));
        }

        for (var index = 0; index < count; index++)
        {
            var a = outline[index];
            var b = outline[(index + 1) % count];
            var offset = mesh.Positions.Count;
            var av = 1 - (a.Y - bottom) / height;
            var bv = 1 - (b.Y - bottom) / height;
            if (Math.Abs(av - bv) < .02) bv = Math.Max(0, av - .12);
            if (Math.Abs(av - bv) < .02) bv = .12;
            Add(new(a.X, a.Y, depth), atlas?.Rim(index, back: false) ?? new(.4, av));
            Add(new(b.X, b.Y, depth), atlas?.Rim(index + 1, back: false) ?? new(.4, bv));
            Add(new(b.X, b.Y, -depth), atlas?.Rim(index + 1, back: true) ?? new(.6, bv));
            Add(new(a.X, a.Y, -depth), atlas?.Rim(index, back: true) ?? new(.6, av));
            Triangle(offset, offset + 1, offset + 2, reverse: counterclockwise);
            Triangle(offset, offset + 2, offset + 3, reverse: counterclockwise);
        }
        mesh.Freeze();
        return mesh;

        void Add(Point3D point, Point uv)
        {
            mesh.Positions.Add(point);
            mesh.TextureCoordinates.Add(uv);
        }

        void Triangle(int a, int b, int c, bool reverse)
        {
            mesh.TriangleIndices.Add(a);
            mesh.TriangleIndices.Add(reverse ? c : b);
            mesh.TriangleIndices.Add(reverse ? b : c);
        }
    }

    private static MeshGeometry3D Beam(Point3D start, Point3D end, double radius)
    {
        var direction = end - start;
        direction.Normalize();
        var right = Vector3D.CrossProduct(direction, Math.Abs(direction.Y) < .9 ? new(0, 1, 0) : new(1, 0, 0));
        right.Normalize();
        var up = Vector3D.CrossProduct(right, direction);
        var mesh = new MeshGeometry3D();
        foreach (var p in new[] { start, end })
        {
            mesh.Positions.Add(p + (right + up) * radius);
            mesh.Positions.Add(p + (right - up) * radius);
            mesh.Positions.Add(p + (-right - up) * radius);
            mesh.Positions.Add(p + (-right + up) * radius);
        }
        for (var index = 0; index < 4; index++)
        {
            var next = (index + 1) % 4;
            foreach (var vertex in new[] { index, next, next + 4, index, next + 4, index + 4 })
                mesh.TriangleIndices.Add(vertex);
        }
        mesh.Freeze();
        return mesh;
    }
}
