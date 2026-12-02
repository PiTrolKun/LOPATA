using System.Windows;
using System.Windows.Controls;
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

internal sealed partial class ThrowingGameLauncherViewport : Grid
{
    private static readonly Material Platform = ThrowingGameLauncherRig.Surface(60, 84, 99, 9);
    private static readonly Material ZoneLine = ThrowingGameLauncherRig.Surface(72, 196, 160, 12);
    private static readonly Material TrailLine = ThrowingGameLauncherRig.Surface(114, 199, 255, 24);
    private static readonly Material TargetMount = ThrowingGameLauncherRig.Surface(93, 72, 53, 10);
    private static readonly Vector3D Up = new(0, 1, 0);
    private readonly OrthographicCamera _camera = new() { UpDirection = Up };
    private readonly Viewport3D _view;
    private readonly Model3DGroup _terrain = new();
    private readonly Model3DGroup _roundTarget = new();
    private readonly Model3DGroup _marks = new();
    private readonly Model3DGroup _trail = new();
    private readonly Model3DGroup _parts = new();
    private readonly List<ThrowingGameStandPartModel> _partModels = [];
    private readonly Dictionary<GeometryModel3D, int> _partIndices = new();
    private readonly ThrowingGameLauncherRig _rig = new();
    private readonly MatrixTransform3D _shovelPose = new();
    private readonly Model3DGroup _shovel = new();
    private double _trailRadius;
    private Rect3D _bounds;
    private Rect3D _placementBounds = Rect3D.Empty;
    private GeometryModel3D? _land;
    private Action<ThrowingGameZonePoint?, int?>? _picked;
    private Point? _clickStart;
    private Point? _drag;
    private double _yaw = .55;
    private double _pitch = .36;
    private double _zoom = 1;

    internal ThrowingGameLauncherViewport(Model3D shovel)
    {
        MinHeight = 250;
        ClipToBounds = true;
        Background = new SolidColorBrush(Color.FromRgb(31, 39, 51));
        Cursor = Cursors.SizeAll;
        _shovel.Children.Add(shovel);
        _shovel.Transform = _shovelPose;
        var root = new Model3DGroup
        {
            Children =
            {
                new AmbientLight(Color.FromRgb(158, 158, 158)),
                new DirectionalLight(Colors.White, new(-.46, -.69, -.78)),
                _terrain, _marks, _trail, _roundTarget, _parts, _rig.Model, _shovel
            }
        };
        _view = new Viewport3D { Camera = _camera, ClipToBounds = true, IsHitTestVisible = false };
        _view.Children.Add(new ModelVisual3D { Content = root });
        Children.Add(_view);
        SizeChanged += (_, _) => UpdateCamera();
        PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (_authoredCamera is not null)
            {
                if (!CanEditCamera) return;
                Focus();
            }
            if (!CaptureMouse()) return;
            _drag = args.GetPosition(this);
            _clickStart = _picked is null ? null : _drag;
            args.Handled = true;
        };
        PreviewMouseLeftButtonUp += (_, args) =>
        {
            var click = _clickStart is not null;
            ReleaseMouseCapture();
            if (click) Pick(args.GetPosition(_view));
        };
        LostMouseCapture += (_, _) => _drag = _clickStart = null;
        PreviewMouseMove += Orbit;
        PreviewMouseWheel += (_, args) =>
        {
            if (_authoredCamera is { } camera)
            {
                if (!CanEditCamera) return;
                EditCamera(camera with { Width = Math.Clamp(camera.Width * Math.Exp(-args.Delta / 120d * .13),
                    .001, 1e8) });
                args.Handled = true;
                return;
            }
            _zoom = Math.Clamp(_zoom * Math.Exp(-args.Delta / 120d * .13), .38, 4);
            UpdateCamera();
            args.Handled = true;
        };
    }

    internal void Update(ThrowingGameLauncherFrame frame, Matrix3D shovel, double modelScale = 1)
    {
        _rig.Update(frame, modelScale);
        _shovelPose.Matrix = shovel;
    }

    internal void SetShovel(Model3D shovel)
    {
        _shovel.Children.Clear();
        _shovel.Children.Add(shovel);
    }

    internal void SetTarget(Model3D? target)
    {
        _roundTarget.Children.Clear();
        if (target is not null) _roundTarget.Children.Add(target);
        UpdateCamera();
    }

    internal void SetStandTarget(ThrowingGameLauncherScene scene, ThrowingGameRoundTargetSettings settings, BitmapSource? image)
    {
        var target = ThrowingGameRoundTarget.AtAuthoredAnchor(scene, -scene.Forward,
            scene.ShovelLength * settings.DiameterInShovels, settings.CenterSoftness, default);
        var model = ThrowingGameRoundTargetModel.Create(target.Center, target.Normal, target.Radius, target.Thickness,
            image, settings.Stretch, settings.Zoom, settings.OffsetX, settings.OffsetY);
        if (target.Center.Y - target.Radius > scene.Target.Y + .005)
        {
            var radius = Math.Clamp(target.Radius * .065, .004, .035);
            var under = target.Center - Up * (.65 * target.Radius);
            model = new Model3DGroup
            {
                Children = { ThrowingGameLauncherRig.Rod(scene.Target, under, radius, TargetMount), model }
            };
        }
        SetTarget(model);
    }

    internal void EnablePlacement(Action<ThrowingGameZonePoint?, int?> picked)
    {
        _picked = picked;
        _view.IsHitTestVisible = true;
    }

    internal void SetParts(ThrowingGameStandInstance[] instances, Func<string, BitmapSource?> resolveTexture, int selectedIndex = -1)
    {
        var existing = _partModels.ToDictionary(model => model.Id);
        var textures = new Dictionary<string, Material>(StringComparer.Ordinal);
        _parts.Children.Clear();
        _partIndices.Clear();
        _partModels.Clear();
        for (var index = 0; index < instances.Length; index++)
        {
            var instance = instances[index];
            var model = existing.TryGetValue(instance.Placement.Id, out var previous) && ReferenceEquals(previous.Part, instance.Part)
                ? previous : new ThrowingGameStandPartModel(instance, resolveTexture, textures);
            model.UpdatePose(instance.Pose);
            model.Select(index == selectedIndex);
            _partModels.Add(model);
            _parts.Children.Add(model.Visual);
            foreach (var mesh in model.Meshes) _partIndices.Add(mesh, index);
        }
        _placementBounds = _parts.Bounds;
        UpdateCamera();
    }

    internal void SelectPart(int index)
    {
        for (var i = 0; i < _partModels.Count; i++) _partModels[i].Select(i == index);
    }

    internal void UpdateParts(Matrix3D[] poses)
    {
        for (var i = 0; i < Math.Min(poses.Length, _partModels.Count); i++) _partModels[i].UpdatePose(poses[i]);
    }

    internal void ResetStandView() => ResetView(true);

    internal void TopStandView()
    {
        _yaw = 0;
        _pitch = Math.PI / 2;
        _zoom = 1;
        UpdateCamera();
    }

    internal void ShowPreview(double distance, double objectScale = 1)
    {
        _land = null;
        _terrain.Children.Clear();
        _marks.Children.Clear();
        _trail.Children.Clear();
        var halfWidth = 1.5 * objectScale;
        var front = -.75 * objectScale;
        var back = distance + halfWidth;
        var floor = ThrowingGameSideSceneViewport.Quad(new(-halfWidth, 0, front), new(-halfWidth, 0, back),
            new(halfWidth, 0, back), new(halfWidth, 0, front));
        _terrain.Children.Add(ThrowingGameProjectileModel.Surface(floor, Platform));
        _bounds = new(-1.03 * objectScale, 0, -.45 * objectScale, 2.06 * objectScale,
            ThrowingGameLauncherAnimation.Height * 1.2 * objectScale, distance + .90 * objectScale);
        ResetView(false);
    }

    internal void ShowStand(ThrowingGameLauncherScene scene, MeshGeometry3D geometry, BitmapSource? frame)
    {
        _terrain.Children.Clear();
        _marks.Children.Clear();
        _trail.Children.Clear();
        _trailRadius = .012 * scene.ShovelLength;
        var zoneOffset = Up * (.027 * scene.ShovelLength);
        var zoneRadius = .013 * scene.ShovelLength;
        var material = new DiffuseMaterial(ThrowingGameTopCollisionControl.FrameBrush(frame));
        material.Freeze();
        var land = ThrowingGameProjectileModel.Surface(geometry, material);
        land.Transform = new MatrixTransform3D(scene.SceneToWorld);
        _land = land;
        _terrain.Children.Add(land);
        var vertices = scene.Zone.Vertices;
        for (var index = 0; index < vertices.Length; index++)
        {
            var a = vertices[index];
            var b = vertices[(index + 1) % vertices.Length];
            var last = scene.SceneToWorld.Transform(scene.SceneZonePoint(a));
            const int segments = 8;
            for (var section = 1; section <= segments; section++)
            {
                var fraction = (double)section / segments;
                var next = scene.SceneToWorld.Transform(scene.SceneZonePoint(
                    new(a.X + fraction * (b.X - a.X), a.Z + fraction * (b.Z - a.Z))));
                _marks.Children.Add(ThrowingGameLauncherRig.Rod(last + zoneOffset, next + zoneOffset, zoneRadius, ZoneLine));
                last = next;
            }
        }
        _bounds = land.Transform.TransformBounds(geometry.Bounds);
        _bounds.Union(scene.Start + Up * scene.ThrowerHeight);
        ResetView(true);
    }

    internal void ShowTrail(ThrowingGameLauncherTrial? result, Point3D center)
    {
        _trail.Children.Clear();
        if (result is null || result.Samples.Length < 2) return;
        var last = result.Samples[0].Pose.Transform(center);
        var stride = Math.Max(1, (result.Samples.Length - 1) / 80);
        for (var index = stride; index < result.Samples.Length; index += stride)
        {
            var next = result.Samples[index].Pose.Transform(center);
            if ((next - last).LengthSquared > 1e-8)
                _trail.Children.Add(ThrowingGameLauncherRig.Rod(last, next, _trailRadius, TrailLine));
            last = next;
        }
        var finish = result.Contact?.Point ?? result.Samples[^1].Pose.Transform(center);
        if ((finish - last).LengthSquared > 1e-8)
            _trail.Children.Add(ThrowingGameLauncherRig.Rod(last, finish, _trailRadius, TrailLine));
    }

    internal static ThrowingGameLauncherTarget CreateTarget(ThrowingGameLauncherScene scene)
    {
        var transform = TargetTransform(scene);
        return new(ThrowingGameCalibrationViewport.MannequinModel.Children.OfType<GeometryModel3D>()
            .Select(model => model.Transform.Value * transform));
    }

    private static Matrix3D TargetTransform(ThrowingGameLauncherScene scene) =>
        ThrowingGameCalibrationViewport.MannequinAt(scene.Target, scene.TargetHeight,
            ThrowingGameCalibrationProjection.ObjectRotation(scene.Calibration));

    private void ResetView(bool stand)
    {
        _yaw = stand ? .72 : .70;
        _pitch = stand ? .74 : .24;
        _zoom = 1;
        UpdateCamera();
    }

    private void Orbit(object sender, MouseEventArgs args)
    {
        if (_drag is not { } last) return;
        var cursor = args.GetPosition(this);
        if (_clickStart is { } start
            && Math.Abs(cursor.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(cursor.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _clickStart = null;
        var offset = cursor - last;
        _drag = cursor;
        if (_authoredCamera is { } camera)
        {
            if (CanEditCamera) EditCamera(ThrowingGameCameraPose.At(camera.Focus, camera.Yaw - offset.X * .009,
                camera.Pitch + offset.Y * .009, camera.Width));
            return;
        }
        _yaw = Math.IEEERemainder(_yaw - offset.X * .009, 2 * Math.PI);
        _pitch = Math.Clamp(_pitch + offset.Y * .009, -.10, 1.53);
        UpdateCamera();
    }

    private void Pick(Point cursor)
    {
        if (_land?.Geometry is not MeshGeometry3D terrain || !new Rect(_view.RenderSize).Contains(cursor)) return;
        RayMeshGeometry3DHitTestResult? nearestTerrain = null;
        var partDistance = double.PositiveInfinity;
        int? partIndex = null;
        VisualTreeHelper.HitTest(_view, null, result =>
        {
            if (result is not RayMeshGeometry3DHitTestResult hit) return HitTestResultBehavior.Continue;
            if (ReferenceEquals(hit.ModelHit, _land)
                && (nearestTerrain is null || hit.DistanceToRayOrigin < nearestTerrain.DistanceToRayOrigin))
                nearestTerrain = hit;
            else if (hit.ModelHit is GeometryModel3D geometry && _partIndices.TryGetValue(geometry, out var index)
                && hit.DistanceToRayOrigin < partDistance)
            {
                partDistance = hit.DistanceToRayOrigin;
                partIndex = index;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(cursor));

        ThrowingGameZonePoint? ground = null;
        if (nearestTerrain is { } surface)
        {
            if (partDistance > surface.DistanceToRayOrigin + 1e-6) partIndex = null;
            // Read the original ground coordinates from the hit triangle through camera and gravity rotations.
            var uv = terrain.TextureCoordinates;
            var point = (Vector)uv[surface.VertexIndex1] * surface.VertexWeight1
                + (Vector)uv[surface.VertexIndex2] * surface.VertexWeight2
                + (Vector)uv[surface.VertexIndex3] * surface.VertexWeight3;
            ground = new(Math.Clamp(point.X, 0, 1), Math.Clamp(point.Y, 0, 1));
        }
        _picked?.Invoke(ground, partIndex);
    }

    private void UpdateCamera()
    {
        if (_bounds.IsEmpty || ActualWidth <= 0 || ActualHeight <= 0) return;
        var bounds = Rect3D.Union(Rect3D.Union(_bounds, _roundTarget.Bounds), _placementBounds);
        var center = new Point3D(bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2);
        if (_authoredCamera is { } camera)
        {
            ApplyAuthoredCamera(camera, center, bounds.Size);
            return;
        }
        var facing = new Vector3D(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch));
        var right = new Vector3D(Math.Cos(_yaw), 0, -Math.Sin(_yaw));
        var up = Vector3D.CrossProduct(facing, right);
        var sizes = bounds.Size;
        double Project(Vector3D axis) => Math.Abs(axis.X) * sizes.X + Math.Abs(axis.Y) * sizes.Y + Math.Abs(axis.Z) * sizes.Z;
        _camera.Width = Math.Max(Project(right), Project(up) * ActualWidth / ActualHeight) * 1.13 * _zoom;
        var distance = 4 * new Vector3D(sizes.X, sizes.Y, sizes.Z).Length;
        _camera.Position = center + facing * distance;
        _camera.LookDirection = -facing;
        _camera.UpDirection = up;
        _camera.NearPlaneDistance = .001;
        _camera.FarPlaneDistance = distance * 3;
    }
}
