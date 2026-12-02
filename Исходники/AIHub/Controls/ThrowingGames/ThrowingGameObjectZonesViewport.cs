using System.Diagnostics;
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
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameObjectZonesViewport : Grid
{
    private const double InitialYaw = .55;
    private const double InitialPitch = .78;
    private static readonly Rect FootprintUv = new(0, 0, 1, 1);
    private static readonly Model3DGroup ShovelMarker = ThrowingGameProjectileModel.Create();
    private readonly Viewport3D _viewport = new() { ClipToBounds = true };
    private readonly OrthographicCamera _camera = new() { UpDirection = new(0, 1, 0) };
    private readonly MatrixTransform3D _sceneToLevel = new();
    private readonly Model3DGroup _scene = new();
    private readonly Model3DGroup _objectMarkers = new();
    private readonly GeometryModel3D _support = new();
    private readonly GeometryModel3D _zoneOverlay = new();
    private readonly GeometryModel3D[] _sidePlanes = [new(), new(), new()];
    private Rect3D _bounds = Rect3D.Empty;
    private bool _side;
    private bool? _sortedFromFront;
    private double _yaw = InitialYaw;
    private double _pitch = InitialPitch;
    private double _zoom = 1;
    private Point? _pointer;
    private bool _orbiting;
    private CancellationTokenSource? _loading;

    internal ThrowingGameObjectZonesViewport()
    {
        Background = new SolidColorBrush(Color.FromRgb(32, 38, 48));
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        _scene.Transform = _sceneToLevel;
        var model = new Model3DGroup
        {
            Children =
            {
                new AmbientLight(Color.FromRgb(150, 150, 150)),
                new DirectionalLight(Color.FromRgb(186, 186, 186), new(-.46, -.81, -.68)), _scene
            }
        };
        _viewport.Children.Add(new ModelVisual3D { Content = model });
        _viewport.Camera = _camera;
        Children.Add(_viewport);
        // Keep placement references visible over the scenery without intercepting clicks on the floor.
        var markerViewport = new Viewport3D { Camera = _camera, ClipToBounds = true, IsHitTestVisible = false };
        markerViewport.Children.Add(new ModelVisual3D
        {
            Content = new Model3DGroup { Children = { new AmbientLight(Colors.White), _objectMarkers } }
        });
        Children.Add(markerViewport);
        SizeChanged += (_, _) => UpdateCamera();
        PreviewMouseLeftButtonDown += StartGesture;
        PreviewMouseLeftButtonUp += FinishGesture;
        PreviewMouseMove += (_, args) => MoveGesture(args.GetPosition(this));
        LostMouseCapture += (_, _) => ClearGesture();
        PreviewMouseWheel += Zoom;
        Unloaded += (_, _) => _loading?.Cancel();
    }

    internal event Action<ThrowingGameZonePoint>? PointPicked;
    internal double WidthToDepth { get; private set; } = 1;
    internal bool HasSupport { get; private set; }

    internal void SetTop(ThrowingGameCollisionMesh mesh, Matrix3D sceneToLevel, ThrowingGameLayout? layout = null)
    {
        ClearScene(side: false, sceneToLevel);
        HasSupport = mesh.TriangleCount > 0;
        if (!HasSupport) return;
        WidthToDepth = mesh.SpanX / mesh.SpanZ;
        var material = new DiffuseMaterial(ThrowingGameTopCollisionControl.ClayBrush);
        material.Freeze();
        SetMaterial(_support, material);
        if (layout is not null)
        {
            var sizes = ThrowingGameTopObjectSizes.From(layout, mesh.SpanZ);
            if (AnchorAt(layout.ShovelX, layout.ShovelY) is { } start)
            {
                var scale = sizes.ShovelLength / ThrowingGameLauncherAnimation.ShovelLength;
                var transform = Matrix3D.Identity;
                transform.Scale(new(scale, scale, scale));
                transform.Translate((Vector3D)start);
                AddMarker(ShovelMarker, transform);
            }
            if (AnchorAt(layout.EnemyX, layout.EnemyY) is { } target)
                AddMarker(ThrowingGameCalibrationViewport.MannequinModel,
                    ThrowingGameCalibrationViewport.MannequinAt(target, sizes.OpponentHeight, Matrix3D.Identity));
        }
        LoadAsync(token => ThrowingGameTopCollisionControl.BuildGeometry(mesh, token), geometry =>
        {
            SetSurface(geometry, Math.Min(mesh.SpanX, mesh.SpanZ));
            _bounds = geometry.Bounds;
            UpdateCamera();
        });

        Point3D? AnchorAt(double u, double v)
        {
            if (layout is null || ThrowingGameSideObjectPlacement.InCrop(layout, u, v) is not { } marker) return null;
            var x = (marker.X - .5) * mesh.SpanX;
            var z = (marker.Y - .5) * mesh.SpanZ;
            return mesh.TryGetHeight(x, z, out var y) ? sceneToLevel.Transform(new Point3D(x, y, z)) : null;
        }

        void AddMarker(Model3D geometry, Matrix3D transform) => _objectMarkers.Children.Add(new Model3DGroup
        {
            Transform = new MatrixTransform3D(transform),
            Children = { geometry }
        });
    }

    internal void SetSide(BitmapSource frame, ThrowingGameSideSceneAssembly assembly, ThrowingGameLayout? layout = null)
    {
        ClearScene(side: true, Matrix3D.Identity);
        const double width = ThrowingGameSideSceneViewport.WidthInScene;
        var height = width * frame.PixelHeight / frame.PixelWidth;
        var back = -assembly.BackgroundDistance * width;
        var front = assembly.ForegroundDistance * width;
        _sidePlanes[0].Geometry = ImagePlane(front);
        _sidePlanes[1].Geometry = ImagePlane(0);
        _sidePlanes[2].Geometry = ImagePlane(back);
        HasSupport = assembly.Ground is { IsValid: true };
        if (assembly.Ground is { IsValid: true } ground)
        {
            const double minimumHalfDepth = ThrowingGameSideSceneViewport.MinimumFloorHalfDepth;
            back = Math.Min(back, -minimumHalfDepth);
            front = Math.Max(front, minimumHalfDepth);
            var start = Math.Min(ground.X1, ground.X2);
            var end = Math.Max(ground.X1, ground.X2);
            var x0 = (start - .5) * width;
            var x1 = (end - .5) * width;
            var y0 = (.5 - ground.At(start)) * height;
            var y1 = (.5 - ground.At(end)) * height;
            WidthToDepth = (x1 - x0) / (front - back);
            SetMaterial(_support, ThrowingGameSideSceneViewport.GroundMaterial);
            SetSurface(ThrowingGameSideSceneViewport.Quad(new(x0, y0, back), new(x0, y0, front),
                new(x1, y1, front), new(x1, y1, back)), Math.Min(x1 - x0, front - back));
        }
        var placement = assembly.Data.Settings.Placement;
        if ((placement?.Shovel ?? (layout is null ? null : ThrowingGameSideObjectPlacement.InCrop(layout, layout.ShovelX, layout.ShovelY))) is { } shovel)
            _objectMarkers.Children.Add(ThrowingGameSideSceneViewport.CreatePlacementMarker(false, false,
                shovel, assembly.DepthInSceneWidths(placement?.ShovelDepth ?? 0), height));
        if ((placement?.Enemy ?? (layout is null ? null : ThrowingGameSideObjectPlacement.InCrop(layout, layout.EnemyX, layout.EnemyY))) is { } enemy)
            _objectMarkers.Children.Add(ThrowingGameSideSceneViewport.CreatePlacementMarker(true, false,
                enemy, assembly.DepthInSceneWidths(placement?.EnemyDepth ?? 0), height));
        _bounds = new Rect3D(-width / 2, -height / 2, back, width, height, front - back);
        UpdateCamera();
        var frozenFrame = frame.IsFrozen ? frame : (BitmapSource)frame.GetCurrentValueAsFrozen();
        LoadAsync(token => ThrowingGameSideSceneViewport.BuildMaterials(frozenFrame, assembly, token,
            includeConflictOverlay: false), materials =>
        {
            for (var index = 0; index < _sidePlanes.Length; index++)
                SetMaterial(_sidePlanes[index], materials[index].Original);
            if (materials.All(plane => plane.Original is null))
                SetMaterial(_sidePlanes[1], new DiffuseMaterial(new ImageBrush(frozenFrame)));
        });

        MeshGeometry3D ImagePlane(double z) => ThrowingGameSideSceneViewport.Quad(
            new(-width / 2, height / 2, z), new(-width / 2, -height / 2, z),
            new(width / 2, -height / 2, z), new(width / 2, height / 2, z));
    }

    internal void SetZones(ThrowingGameObjectZones zones, ThrowingGameZonePurpose active,
        IReadOnlyList<ThrowingGameZonePoint> draft)
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            foreach (var zone in zones.Zones.OrderBy(zone => zone.Purpose == active))
            {
                if (zone.Triangulate().Length == 0) continue;
                var tint = ZoneColor(zone.Purpose);
                var selected = zone.Purpose == active;
                var fill = new SolidColorBrush(Color.FromArgb(selected ? (byte)104 : (byte)66, tint.R, tint.G, tint.B));
                context.DrawGeometry(fill, new Pen(new SolidColorBrush(tint), selected ? .005 : .0035),
                    Footprint(zone.Vertices, closed: true));
            }
            if (draft.Count > 0)
            {
                var tint = new SolidColorBrush(ZoneColor(active));
                context.DrawGeometry(null, new Pen(tint, .005), Footprint(draft, closed: false));
                foreach (var vertex in draft)
                    context.DrawEllipse(tint, null, new Point(vertex.X, vertex.Z), .007, .007);
            }
        }
        var brush = new DrawingBrush(drawing)
        {
            Viewbox = FootprintUv, ViewboxUnits = BrushMappingMode.Absolute,
            Viewport = FootprintUv, ViewportUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill
        };
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        SetMaterial(_zoneOverlay, material);
    }

    internal void ResetView()
    {
        _yaw = InitialYaw;
        _pitch = InitialPitch;
        _zoom = 1;
        UpdateCamera();
    }

    private void ClearScene(bool side, Matrix3D sceneToLevel)
    {
        _loading?.Cancel();
        _loading = null;
        _side = side;
        _sceneToLevel.Matrix = sceneToLevel;
        _bounds = Rect3D.Empty;
        _objectMarkers.Children.Clear();
        _support.Geometry = _zoneOverlay.Geometry = null;
        WidthToDepth = 1;
        foreach (var plane in _sidePlanes) SetMaterial(plane, null);
        _sortedFromFront = null;
        SortScene(fromFront: true);
    }

    private void SetSurface(MeshGeometry3D geometry, double scale)
    {
        _support.Geometry = _zoneOverlay.Geometry = geometry;
        // A small local-height lift separates the zone texture from the same unmodified support triangles.
        _zoneOverlay.Transform = new TranslateTransform3D(0, .002 * scale, 0);
    }

    private async void LoadAsync<T>(Func<CancellationToken, T> build, Action<T> apply)
    {
        var request = new CancellationTokenSource();
        _loading = request;
        try
        {
            var result = await Task.Run(() => build(request.Token), request.Token);
            await Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(_loading, request) && !request.IsCancellationRequested) apply(result);
            });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Trace.TraceError("Object zones viewport: {0}", error);
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_loading, request)) _loading = null;
                    request.Dispose();
                });
            }
        }
    }

    private void UpdateCamera()
    {
        if (_bounds.IsEmpty || ActualWidth <= 1 || ActualHeight <= 1) return;
        var bounds = _sceneToLevel.TransformBounds(_bounds);
        var half = new Vector3D(bounds.SizeX / 2, bounds.SizeY / 2, bounds.SizeZ / 2);
        var center = bounds.Location + half;
        var offset = new Vector3D(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch));
        var right = new Vector3D(Math.Cos(_yaw), 0, -Math.Sin(_yaw));
        var up = Vector3D.CrossProduct(offset, right);
        var aspect = ActualWidth / ActualHeight;
        var distance = Math.Max(.01, 4 * half.Length);
        _camera.Width = 2.22 * Math.Max(Extent(right), Extent(up) * aspect) * _zoom;
        _camera.Position = center + offset * distance;
        _camera.LookDirection = -offset * distance;
        _camera.NearPlaneDistance = .03 * distance;
        _camera.FarPlaneDistance = 3 * distance;
        SortScene(offset.Z >= 0);

        double Extent(Vector3D axis) => Math.Abs(axis.X) * half.X + Math.Abs(axis.Y) * half.Y + Math.Abs(axis.Z) * half.Z;
    }

    private void SortScene(bool fromFront)
    {
        if (_sortedFromFront == fromFront) return;
        _sortedFromFront = fromFront;
        _scene.Children.Clear();
        _scene.Children.Add(_support);
        _scene.Children.Add(_zoneOverlay);
        if (!_side) return;
        for (var index = 0; index < _sidePlanes.Length; index++)
            _scene.Children.Add(_sidePlanes[fromFront ? 2 - index : index]);
    }

    private void StartGesture(object sender, MouseButtonEventArgs e)
    {
        if (_bounds.IsEmpty || !CaptureMouse()) return;
        _pointer = e.GetPosition(this);
        _orbiting = false;
        e.Handled = true;
    }

    private void FinishGesture(object sender, MouseButtonEventArgs e)
    {
        if (_pointer is null) return;
        var release = e.GetPosition(this);
        MoveGesture(release);
        var shouldPick = !_orbiting;
        ClearGesture();
        ReleaseMouseCapture();
        if (shouldPick && PickSupport(release) is { } point) PointPicked?.Invoke(point);
        e.Handled = true;
    }

    private void MoveGesture(Point current)
    {
        if (_pointer is not { } previous || current == previous) return;
        var delta = current - previous;
        if (!_orbiting && Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _orbiting = true;
        _pointer = current;
        Cursor = Cursors.SizeAll;
        _yaw = Math.IEEERemainder(_yaw - delta.X * .009, 2 * Math.PI);
        _pitch = Math.Clamp(_pitch + delta.Y * .009, .12, 1.49);
        UpdateCamera();
    }

    private void ClearGesture()
    {
        _pointer = null;
        _orbiting = false;
        Cursor = Cursors.Cross;
    }

    private void Zoom(object sender, MouseWheelEventArgs e)
    {
        if (_bounds.IsEmpty) return;
        _zoom = Math.Clamp(_zoom * Math.Exp(-e.Delta / 120d * .14), .12, 6);
        UpdateCamera();
        e.Handled = true;
    }

    private ThrowingGameZonePoint? PickSupport(Point cursor)
    {
        if (!new Rect(RenderSize).Contains(cursor) || _support.Geometry is not MeshGeometry3D geometry) return null;
        RayMeshGeometry3DHitTestResult? nearest = null;
        VisualTreeHelper.HitTest(_viewport, null, result =>
        {
            if (result is RayMeshGeometry3DHitTestResult hit && ReferenceEquals(hit.ModelHit, _support)
                && (nearest is null || hit.DistanceToRayOrigin < nearest.DistanceToRayOrigin)) nearest = hit;
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(cursor));
        if (nearest is not { } face) return null;
        var uv = geometry.TextureCoordinates;
        var point = (Vector)uv[face.VertexIndex1] * face.VertexWeight1
            + (Vector)uv[face.VertexIndex2] * face.VertexWeight2
            + (Vector)uv[face.VertexIndex3] * face.VertexWeight3;
        return new(Math.Clamp(point.X, 0, 1), Math.Clamp(point.Y, 0, 1));
    }

    private static StreamGeometry Footprint(IReadOnlyList<ThrowingGameZonePoint> vertices, bool closed)
    {
        var path = new StreamGeometry();
        using var context = path.Open();
        context.BeginFigure(new(vertices[0].X, vertices[0].Z), isFilled: closed, isClosed: closed);
        for (var index = 1; index < vertices.Count; index++)
            context.LineTo(new(vertices[index].X, vertices[index].Z), isStroked: true, isSmoothJoin: true);
        return path;
    }

    private static void SetMaterial(GeometryModel3D model, Material? material) => model.Material = model.BackMaterial = material;

    private static Color ZoneColor(ThrowingGameZonePurpose purpose) => purpose switch
    {
        ThrowingGameZonePurpose.ShovelMovement => Color.FromRgb(255, 202, 101),
        ThrowingGameZonePurpose.EnemyMovement => Color.FromRgb(101, 216, 248),
        _ => Color.FromRgb(213, 160, 247)
    };
}
