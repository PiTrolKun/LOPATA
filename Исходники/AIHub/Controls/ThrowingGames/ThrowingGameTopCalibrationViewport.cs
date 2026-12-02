using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameTopCalibrationViewport : Grid
{
    private const double SupportFraction = .64;
    private static readonly ConditionalWeakTable<ThrowingGameCollisionMesh, Task<MeshGeometry3D>> GeometryBuilds = new();
    private readonly Viewport3D _viewport = new() { ClipToBounds = true };
    private readonly OrthographicCamera _camera = new() { UpDirection = new(0, 1, 0) };
    private readonly MatrixTransform3D _sceneToLevel = new();
    private readonly GeometryModel3D _surface = new();
    private readonly Model3DGroup _figure = new();
    private readonly bool _mannequin;
    private readonly GravityGuide? _gravityGuide;
    private ThrowingGameCollisionMesh? _mesh;
    private ThrowingGameCalibrationPose _pose = new();
    private Matrix3D _poseInScene = Matrix3D.Identity;
    private double _worldScale;
    private bool _across;
    private double _yaw = .66;
    private double _pitch = .58;
    private double _zoom = 1;
    private Point? _drag;

    internal ThrowingGameTopCalibrationViewport(bool mannequin)
    {
        _mannequin = mannequin;
        ClipToBounds = true;
        Background = new SolidColorBrush(Color.FromRgb(32, 38, 48));
        var clay = new DiffuseMaterial(ThrowingGameTopCollisionControl.ClayBrush);
        clay.Freeze();
        _surface.Material = _surface.BackMaterial = clay;
        var model = new Model3DGroup();
        model.Children.Add(new AmbientLight(Color.FromRgb(151, 151, 151)));
        model.Children.Add(new DirectionalLight(Colors.White, new(-.46, -.81, -.68)));
        model.Children.Add(new Model3DGroup { Transform = _sceneToLevel, Children = { _surface, _figure } });
        _viewport.Children.Add(new ModelVisual3D { Content = model });
        _viewport.Camera = _camera;
        Children.Add(_viewport);
        if (mannequin)
        {
            Cursor = Cursors.Cross;
            PreviewMouseLeftButtonDown += PickFoot;
            PreviewMouseRightButtonDown += BeginOrbit;
            PreviewMouseRightButtonUp += EndOrbit;
            PreviewMouseMove += Orbit;
            LostMouseCapture += (_, _) => StopOrbit();
            PreviewMouseWheel += Zoom;
        }
        else
        {
            _gravityGuide = new GravityGuide { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
            Children.Add(_gravityGuide);
        }
        SizeChanged += (_, _) => UpdateCamera();
    }

    internal event Action<double, double>? FootPicked;

    internal void SetScene(ThrowingGameCollisionMesh? mesh, Matrix3D sceneToLevel)
    {
        var changed = !ReferenceEquals(_mesh, mesh);
        if (!changed && _sceneToLevel.Matrix == sceneToLevel) return;
        _sceneToLevel.Matrix = sceneToLevel;
        if (changed)
        {
            _mesh = mesh;
            _surface.Geometry = null;
            if (_gravityGuide is not null) _gravityGuide.Visibility = Visibility.Collapsed;
            if (mesh is { TriangleCount: > 0 }) _ = LoadGeometry(mesh);
        }
        UpdateMannequin();
        UpdateCamera();
    }

    internal void SetAcross(bool across)
    {
        if (_across == across) return;
        _across = across;
        UpdateCamera();
    }

    internal void SetMannequin(ThrowingGameCalibrationPose pose, Matrix3D poseInScene, double worldScale)
    {
        if (_pose == pose && _poseInScene == poseInScene && _worldScale == worldScale) return;
        _pose = pose;
        _poseInScene = poseInScene;
        _worldScale = worldScale;
        UpdateMannequin();
    }

    private async Task LoadGeometry(ThrowingGameCollisionMesh mesh)
    {
        var geometry = await GeometryBuilds.GetValue(mesh,
            value => Task.Run(() => ThrowingGameTopCollisionControl.BuildGeometry(value))).ConfigureAwait(false);
        if (Dispatcher.HasShutdownStarted) return;
        await Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(_mesh, mesh)) return;
            _surface.Geometry = geometry;
            if (_gravityGuide is not null) _gravityGuide.Visibility = Visibility.Visible;
            UpdateMannequin();
            UpdateCamera();
        });
    }

    private void UpdateMannequin()
    {
        if (!_mannequin) return;
        if (_mesh is not { TriangleCount: > 0 } mesh || _surface.Geometry is null
            || !double.IsFinite(_worldScale) || _worldScale <= 0)
        {
            _figure.Children.Clear();
            return;
        }
        var x = (_pose.FootU - .5) * mesh.SpanX;
        var z = (_pose.FootV - .5) * mesh.SpanZ;
        var y = mesh.TryGetHeight(x, z, out var support) ? support : mesh.MinHeight;
        var transform = _poseInScene;
        transform.Scale(new(_worldScale, _worldScale, _worldScale));
        transform.Translate(new(x, y, z));
        _figure.Transform = new MatrixTransform3D(transform);
        if (_figure.Children.Count == 0) _figure.Children.Add(ThrowingGameCalibrationViewport.MannequinModel);
    }

    private void UpdateCamera()
    {
        if (_surface.Geometry is not MeshGeometry3D geometry || _mesh is not { } mesh
            || ActualWidth <= 1 || ActualHeight <= 1)
            return;
        var aspect = ActualWidth / ActualHeight;
        var bounds = geometry.Bounds;
        var width = Math.Max(Math.Abs(bounds.X), Math.Abs(bounds.X + bounds.SizeX));
        var height = Math.Max(Math.Abs(mesh.MinHeight), Math.Abs(mesh.MaxHeight));
        var depth = Math.Max(Math.Abs(bounds.Z), Math.Abs(bounds.Z + bounds.SizeZ));
        var radius = Math.Max(Math.Sqrt(width * width + height * height + depth * depth), .01);
        Point3D center;
        Vector3D offset;
        if (_mannequin)
        {
            center = _sceneToLevel.Transform(new Point3D(bounds.X + bounds.SizeX / 2,
                bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2));
            offset = new(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch));
            _camera.Width = 2.3 * radius * Math.Max(1, aspect) * _zoom;
        }
        else
        {
            offset = _across ? new(1, 0, 0) : new(0, 0, 1);
            var leveledBounds = _sceneToLevel.TransformBounds(bounds);
            var screenSpan = _across ? leveledBounds.SizeZ : leveledBounds.SizeX;
            const double margin = .06;
            var above = (leveledBounds.Y + leveledBounds.SizeY) / (SupportFraction - margin);
            var below = -leveledBounds.Y / (1 - SupportFraction - margin);
            _camera.Width = Math.Max(1.15 * screenSpan, Math.Max(above, below) * aspect);
            _camera.Width = Math.Max(_camera.Width, radius * .5);
            // Keep the leveled Y=0 reference at a fixed screen height as inclination changes.
            center = new(leveledBounds.X + leveledBounds.SizeX / 2,
                (SupportFraction - .5) * _camera.Width / aspect,
                leveledBounds.Z + leveledBounds.SizeZ / 2);
        }
        var distance = 4 * radius;
        _camera.Position = center + offset * distance;
        _camera.LookDirection = -offset * distance;
        _camera.NearPlaneDistance = Math.Max(.0001, .05 * radius);
        _camera.FarPlaneDistance = 10 * radius;
    }

    private void PickFoot(object sender, MouseButtonEventArgs e)
    {
        if (_drag is not null || _surface.Geometry is not MeshGeometry3D geometry) return;
        RayMeshGeometry3DHitTestResult? nearest = null;
        VisualTreeHelper.HitTest(_viewport, null, result =>
        {
            if (result is RayMeshGeometry3DHitTestResult hit && ReferenceEquals(hit.ModelHit, _surface)
                && (nearest is null || hit.DistanceToRayOrigin < nearest.DistanceToRayOrigin))
                nearest = hit;
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(e.GetPosition(_viewport)));
        if (nearest is not { } surfaceHit) return;
        // Interpolate source UVs on the hit triangle, independently of camera and gravity rotations.
        var texture = geometry.TextureCoordinates;
        var point = (Vector)texture[surfaceHit.VertexIndex1] * surfaceHit.VertexWeight1
            + (Vector)texture[surfaceHit.VertexIndex2] * surfaceHit.VertexWeight2
            + (Vector)texture[surfaceHit.VertexIndex3] * surfaceHit.VertexWeight3;
        FootPicked?.Invoke(Math.Clamp(point.X, 0, 1), Math.Clamp(point.Y, 0, 1));
        e.Handled = true;
    }

    private void BeginOrbit(object sender, MouseButtonEventArgs e)
    {
        if (_surface.Geometry is null || !CaptureMouse()) return;
        _drag = e.GetPosition(this);
        Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void EndOrbit(object sender, MouseButtonEventArgs e)
    {
        if (_drag is null) return;
        StopOrbit();
        ReleaseMouseCapture();
        e.Handled = true;
    }

    private void StopOrbit()
    {
        _drag = null;
        Cursor = Cursors.Cross;
    }

    private void Orbit(object sender, MouseEventArgs e)
    {
        if (_drag is not { } previous) return;
        var current = e.GetPosition(this);
        var delta = current - previous;
        _drag = current;
        _yaw = Math.IEEERemainder(_yaw - delta.X * .009, 2 * Math.PI);
        _pitch = Math.Clamp(_pitch + delta.Y * .009, -1.52, 1.52);
        UpdateCamera();
    }

    private void Zoom(object sender, MouseWheelEventArgs e)
    {
        if (_surface.Geometry is null) return;
        _zoom = Math.Clamp(_zoom * Math.Exp(-e.Delta / 120d * .14), .16, 5);
        UpdateCamera();
        e.Handled = true;
    }

    private sealed class GravityGuide : FrameworkElement
    {
        private static readonly Pen GuidePen = CreatePen();

        protected override void OnRender(DrawingContext drawing)
        {
            var width = ActualWidth;
            var height = ActualHeight;
            if (width < 45 || height < 45) return;
            var floor = height * SupportFraction;
            drawing.DrawLine(GuidePen, new(width * .06, floor), new(width * .94, floor));
            var x = width * .12;
            var tip = new Point(x, floor - 8);
            drawing.DrawLine(GuidePen, new(x, floor - Math.Min(75, height * .36)), tip);
            drawing.DrawLine(GuidePen, tip, new(x - 7, tip.Y - 10));
            drawing.DrawLine(GuidePen, tip, new(x + 7, tip.Y - 10));
        }

        private static Pen CreatePen()
        {
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(255, 91, 83)), 2);
            pen.Freeze();
            return pen;
        }
    }
}
