using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameTopCollisionControl
{
    private static readonly Rect FrameUv = new(0, 0, 1, 1);
    internal static readonly System.Windows.Media.Brush ClayBrush = CreateClayBrush();
    private static readonly ConditionalWeakTable<ThrowingGameCollisionMesh, MeshGeometry3D> MeshGeometry = new();

    private sealed record Preview(ThrowingGameCollisionHeightmap Heightmap, ThrowingGameCollisionMesh Mesh,
        MeshGeometry3D Geometry, Rect3D Bounds, BitmapSource? Texture);

    private static Preview BuildPreview(ThrowingGameTerrainResult terrain, ThrowingGameTopCollisionSettings settings,
        ThrowingGameCollisionHeightmap? heightmap, BitmapSource? texture, CancellationToken token)
    {
        heightmap ??= ThrowingGameCollisionMesh.Read(terrain, token);
        var mesh = heightmap.Build(settings, token);
        var geometry = BuildGeometry(mesh, token);
        if (mesh.TriangleCount == 0) return new(heightmap, mesh, geometry, Rect3D.Empty, null);
        token.ThrowIfCancellationRequested();
        texture ??= TryReadTexture(terrain);
        token.ThrowIfCancellationRequested();
        return new(heightmap, mesh, geometry, geometry.Bounds, texture);
    }

    internal static MeshGeometry3D BuildGeometry(ThrowingGameCollisionMesh mesh, CancellationToken token = default) =>
        MeshGeometry.GetValue(mesh, value => CreateGeometry(value, token));

    private static MeshGeometry3D CreateGeometry(ThrowingGameCollisionMesh mesh, CancellationToken token)
    {
        var builder = new MeshGeometry3D();
        var vertices = mesh.Vertices;
        var faces = mesh.Indices;
        var positions = new Point3DCollection(vertices.Length);
        var uvs = new PointCollection(vertices.Length);
        var indices = new Int32Collection(faces.Length);
        var normals = new Vector3D[vertices.Length];
        for (var i = 0; i < vertices.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            var vertex = vertices[i];
            positions.Add(new(vertex.X, vertex.Y, vertex.Z));
            uvs.Add(new(vertex.U, vertex.V));
        }

        for (var i = 0; i < faces.Length; i += 3)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var a = faces[i];
            var b = faces[i + 1];
            var c = faces[i + 2];
            var normal = Vector3D.CrossProduct(positions[b] - positions[a], positions[c] - positions[a]);
            normals[a] += normal;
            normals[b] += normal;
            normals[c] += normal;
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        var vertexNormals = new Vector3DCollection(normals.Length);
        foreach (var value in normals)
        {
            var unit = value;
            if (unit.LengthSquared > 0) unit.Normalize();
            else unit = new(0, 1, 0);
            vertexNormals.Add(unit);
        }

        builder.Positions = positions;
        builder.TextureCoordinates = uvs;
        builder.TriangleIndices = indices;
        builder.Normals = vertexNormals;
        builder.Freeze();
        return builder;
    }

    internal static BitmapSource? TryReadTexture(ThrowingGameTerrainResult terrain)
    {
        try
        {
            var source = ThrowingGamePerspectiveRaster.ReadImage(terrain.SourcePath);
            var summary = terrain.Summary;
            if (summary.Crop is not [var left, var top, var width, var height]
                || source.PixelWidth != summary.SourceWidth || source.PixelHeight != summary.SourceHeight)
                return null;
            BitmapSource texture = new CroppedBitmap(source, new Int32Rect(left, top, width, height));
            var longest = Math.Max(width, height);
            if (longest > 1800)
            {
                var scale = 1800d / longest;
                texture = new TransformedBitmap(texture, new ScaleTransform(scale, scale));
            }

            texture.Freeze();
            return texture;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static BitmapSource WireTexture(ThrowingGameCollisionMesh mesh, CancellationToken token)
    {
        var longest = Math.Clamp(4 * mesh.LongestSampleAxis, 768, 4096);
        var scale = longest / Math.Max(mesh.SpanX, mesh.SpanZ);
        var width = Math.Max(2, (int)Math.Round(mesh.SpanX * scale));
        var height = Math.Max(2, (int)Math.Round(mesh.SpanZ * scale));
        var pixels = new byte[width * height];
        var coordinates = new (int X, int Y)[mesh.Vertices.Length];
        var vertices = mesh.Vertices;
        for (var index = 0; index < vertices.Length; index++)
        {
            if ((index & 4095) == 0) token.ThrowIfCancellationRequested();
            var point = vertices[index];
            coordinates[index] = ((int)Math.Round(point.U * (width - 1)), (int)Math.Round(point.V * (height - 1)));
        }

        // Draw the real triangle edges in the mesh's source UV space, including the borders of holes.
        var indices = mesh.Indices;
        for (var i = 0; i < indices.Length; i += 3)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var a = coordinates[indices[i]];
            var b = coordinates[indices[i + 1]];
            var c = coordinates[indices[i + 2]];
            Line(a, b);
            Line(b, c);
            Line(c, a);
        }

        var palette = new BitmapPalette([Colors.Transparent, Color.FromArgb(56, 41, 46, 45)]);
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Indexed8, palette, pixels, width);
        bitmap.Freeze();
        return bitmap;

        void Line((int X, int Y) from, (int X, int Y) to)
        {
            var (x, y) = from;
            var dx = Math.Abs(to.X - x);
            var dy = -Math.Abs(to.Y - y);
            var stepX = x < to.X ? 1 : -1;
            var stepY = y < to.Y ? 1 : -1;
            var error = dx + dy;
            while (true)
            {
                pixels[y * width + x] = 1;
                if (x == to.X && y == to.Y) break;
                var doubled = error * 2;
                if (doubled >= dy) { error += dy; x += stepX; }
                if (doubled <= dx) { error += dx; y += stepY; }
            }
        }
    }

    private void UpdateWire()
    {
        _wireBuild?.Cancel();
        ApplyMaterial();
        if (_wire.IsChecked != true || _wireTexture is not null || CurrentMesh is not { TriangleCount: > 0 } mesh) return;
        _wireBuild = new CancellationTokenSource();
        _ = BuildWireAsync(mesh, _wireBuild);
    }

    private async Task BuildWireAsync(ThrowingGameCollisionMesh mesh, CancellationTokenSource build)
    {
        try
        {
            var bitmap = await Task.Run(() => WireTexture(mesh, build.Token), build.Token);
            if (!build.IsCancellationRequested && _wireBuild == build && ReferenceEquals(mesh, CurrentMesh))
            {
                _wireTexture = bitmap;
                ApplyMaterial();
            }
        }
        catch (OperationCanceledException) when (build.IsCancellationRequested) { }
        finally
        {
            if (_wireBuild == build) _wireBuild = null;
            build.Dispose();
        }
    }

    private void ApplyMaterial()
    {
        var texture = _photo.IsChecked == true ? _texture : null;
        var wire = _wire.IsChecked == true ? _wireTexture : null;
        var material = new DiffuseMaterial(SurfaceBrush(texture, wire));
        material.Freeze();
        _surface.Material = material;
        _surface.BackMaterial = material;
    }

    private static System.Windows.Media.Brush SurfaceBrush(BitmapSource? texture, BitmapSource? wire)
    {
        if (wire is null) return FrameBrush(texture);

        var layers = new DrawingGroup();
        layers.Children.Add(texture is not null
            ? new ImageDrawing(texture, FrameUv)
            : new GeometryDrawing(ClayBrush, null, new RectangleGeometry(FrameUv)));
        layers.Children.Add(new ImageDrawing(wire, FrameUv));
        return new DrawingBrush(layers)
        {
            Stretch = Stretch.Fill, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = FrameUv,
            ViewportUnits = BrushMappingMode.Absolute, Viewport = FrameUv
        };
    }

    // The UVs refer to the entire crop even when the mask removes rows or columns at its edges.
    internal static System.Windows.Media.Brush FrameBrush(BitmapSource? texture) => texture is null ? ClayBrush
        : new ImageBrush(texture) { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = FrameUv };

    private static System.Windows.Media.Brush CreateClayBrush()
    {
        var brush = new SolidColorBrush(Color.FromRgb(188, 181, 168));
        brush.Freeze();
        return brush;
    }

    private void UpdateLight()
    {
        var yaw = _lightAzimuth.Value * Math.PI / 180;
        var pitch = _lightElevation.Value * Math.PI / 180;
        _light.Direction = new(-Math.Cos(pitch) * Math.Sin(yaw), -Math.Sin(pitch), -Math.Cos(pitch) * Math.Cos(yaw));
        UpdateValueCaptions();
    }

    private void ResetCamera()
    {
        _yaw = InitialYaw;
        _pitch = InitialPitch;
        _zoom = 1;
        UpdateCamera();
    }

    private void UpdateCamera()
    {
        if (CurrentMesh is not { TriangleCount: > 0 } || _bounds.IsEmpty) return;
        var (width, height, depth) = (_bounds.SizeX, _bounds.SizeY, _bounds.SizeZ);
        var radius = Math.Max(Math.Sqrt(width * width + height * height + depth * depth) / 2, .01);
        var aspect = _viewport.ActualWidth > 1 && _viewport.ActualHeight > 1
            ? _viewport.ActualWidth / _viewport.ActualHeight : 1;
        const double halfVerticalFieldOfView = 37 * Math.PI / 360;
        var halfHorizontalFieldOfView = Math.Atan(Math.Tan(halfVerticalFieldOfView) * aspect);
        _camera.FieldOfView = 2 * halfHorizontalFieldOfView * 180 / Math.PI;
        var distance = radius * 1.12 * _zoom / Math.Sin(Math.Min(halfVerticalFieldOfView, halfHorizontalFieldOfView));
        var center = new Point3D(_bounds.X + width / 2, _bounds.Y + height / 2, _bounds.Z + depth / 2);
        var offset = new Vector3D(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch));
        _camera.Position = center + offset * distance;
        _camera.LookDirection = center - _camera.Position;
        _camera.NearPlaneDistance = Math.Max(distance / 1800, .0001);
        _camera.FarPlaneDistance = Math.Max(distance * 55, _camera.NearPlaneDistance * 2);
    }

    private void BeginDrag(object sender, MouseButtonEventArgs e)
    {
        if (CurrentMesh is not { TriangleCount: > 0 }) return;
        _viewFrame.Focus();
        _drag = e.GetPosition(_viewFrame);
        if (!_viewFrame.CaptureMouse()) _drag = null;
        else _viewFrame.Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void EndDrag(object sender, MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        _drag = null;
        _viewFrame.ReleaseMouseCapture();
        _viewFrame.Cursor = null;
        e.Handled = true;
    }

    private void MoveCamera(object sender, MouseEventArgs e)
    {
        if (_drag is not { } previous) return;
        var location = e.GetPosition(_viewFrame);
        var delta = location - previous;
        _drag = location;
        _yaw = Math.IEEERemainder(_yaw - delta.X * .009, 2 * Math.PI);
        _pitch = Math.Clamp(_pitch + delta.Y * .009, -1.52, 1.52);
        UpdateCamera();
    }

    private void ZoomCamera(object sender, MouseWheelEventArgs e)
    {
        if (CurrentMesh is not { TriangleCount: > 0 }) return;
        _zoom = Math.Clamp(_zoom * Math.Exp(-e.Delta / 120d * .14), .12, 8);
        UpdateCamera();
        e.Handled = true;
    }
}
