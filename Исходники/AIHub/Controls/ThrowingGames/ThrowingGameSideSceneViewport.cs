using System.Diagnostics;
using System.IO;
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

internal sealed partial class ThrowingGameSideSceneViewport : Grid
{
    internal const double WidthInScene = 2;
    internal const double MinimumFloorHalfDepth = ThrowingGameSideStand.MinimumFloorHalfDepthInWidths * WidthInScene;
    private const double InitialYaw = .66;
    private const double InitialPitch = .27;
    private const int MaximumTextureSide = 1800;
    internal static readonly Material GroundMaterial = Matte(Color.FromRgb(84, 108, 92));
    private static readonly Material GroundLineMaterial = Matte(Color.FromRgb(151, 204, 157));

    private readonly Viewport3D _viewport = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly OrthographicCamera _camera = new() { UpDirection = new(0, 1, 0) };
    private readonly Model3DGroup _scene = new();
    private readonly GeometryModel3D[] _planes = [new(), new(), new()];
    private readonly GeometryModel3D _ground = new();
    private readonly GeometryModel3D _groundLine = new();
    private Model3D? _sceneActor;
    private double _sceneActorDepth;
    private Model3D? _sceneTarget;
    private double _sceneTargetDepth;
    private Rect3D? _inspection;
    private readonly bool[] _planeVisibility = [true, true, true];
    private BitmapSource? _frame;
    private ThrowingGameSideSceneAssembly? _assembly;
    private PlaneMaterials[]? _materials;
    private CancellationTokenSource? _textureBuild;
    private bool _showConflicts;
    private bool _frontView;
    private bool? _sortedFromFront;
    private double _height;
    private double _front;
    private double _back;
    private double _yaw = InitialYaw;
    private double _pitch = InitialPitch;
    private double _zoom = 1;
    private Point? _drag;
    private MouseButton _dragButton;
    private bool _orbitStarted;

    internal ThrowingGameSideSceneViewport()
    {
        ClipToBounds = true;
        Background = new SolidColorBrush(Color.FromRgb(32, 38, 48));
        Cursor = Cursors.SizeAll;
        _ground.Material = _ground.BackMaterial = GroundMaterial;
        _groundLine.Material = _groundLine.BackMaterial = GroundLineMaterial;
        var content = new Model3DGroup { Children = { new AmbientLight(Colors.White), _scene } };
        _viewport.Children.Add(new ModelVisual3D { Content = content });
        _viewport.Camera = _camera;
        Children.Add(_viewport);
        InitializePlacement();
        SizeChanged += (_, _) => UpdateCamera();
        PreviewMouseDown += BeginOrbit;
        PreviewMouseUp += EndOrbit;
        PreviewMouseMove += Orbit;
        LostMouseCapture += (_, _) => ClearGesture();
        PreviewMouseWheel += Zoom;
    }

    internal void SetScene(BitmapSource croppedFrame, ThrowingGameSideSceneAssembly assembly)
    {
        var rebuild = !ReferenceEquals(_frame, croppedFrame) || _assembly is not { } previous
            || previous.Data.Width != assembly.Data.Width || previous.Data.Height != assembly.Data.Height
            || previous.Repairs != assembly.Repairs
            || !previous.Owners.AsSpan().SequenceEqual(assembly.Owners)
            || !previous.Conflicts.AsSpan().SequenceEqual(assembly.Conflicts);
        _frame = croppedFrame;
        _assembly = assembly;
        _height = WidthInScene * croppedFrame.PixelHeight / croppedFrame.PixelWidth;
        _front = assembly.ForegroundDistance * WidthInScene;
        _back = -assembly.BackgroundDistance * WidthInScene;
        _sortedFromFront = null;
        SetPlaneGeometry();
        UpdatePlacementGeometry();
        UpdatePlacementSlice();
        UpdateCamera();
        if (!rebuild) return;

        _textureBuild?.Cancel();
        _materials = null;
        ApplyMaterials();
        SceneTexturesChanged?.Invoke();
        var frame = croppedFrame.IsFrozen ? croppedFrame : (BitmapSource)croppedFrame.GetCurrentValueAsFrozen();
        _textureBuild = new CancellationTokenSource();
        _ = LoadTextures(frame, assembly, _textureBuild);
    }

    internal void SetConflictOverlay(bool visible)
    {
        if (_showConflicts == visible) return;
        _showConflicts = visible;
        ApplyMaterials();
    }

    internal void SetPlaneVisibility(int plane, bool visible)
    {
        if (plane is < 1 or > 3 || _planeVisibility[plane - 1] == visible) return;
        _planeVisibility[plane - 1] = visible;
        ApplyMaterials();
    }

    internal void SetSceneActor(Model3D actor, double depth)
    {
        if (ReferenceEquals(_sceneActor, actor) && _sceneActorDepth == depth) return;
        _sceneActor = actor;
        _sceneActorDepth = depth;
        RefreshPlacementSorting();
    }

    internal void SetSceneTarget(Model3D? target, double depth = 0)
    {
        if (ReferenceEquals(_sceneTarget, target) && _sceneTargetDepth == depth) return;
        _sceneTarget = target;
        _sceneTargetDepth = depth;
        RefreshPlacementSorting();
    }

    internal void FrameDetails(Rect3D? bounds)
    {
        if (_inspection.HasValue != bounds.HasValue) _zoom = 1;
        _inspection = bounds;
        UpdateCamera();
    }

    internal void SetFrontView(bool front)
    {
        if (_frontView == front) return;
        CancelGesture();
        _frontView = front;
        UpdatePlacementCursor();
        UpdateCamera();
    }

    internal void ResetView()
    {
        _yaw = InitialYaw;
        _pitch = InitialPitch;
        _zoom = 1;
        UpdateCamera();
    }

    private async Task LoadTextures(BitmapSource frame, ThrowingGameSideSceneAssembly assembly,
        CancellationTokenSource build)
    {
        try
        {
            var materials = await Task.Run(() => BuildMaterials(frame, assembly, build.Token), build.Token);
            await Dispatcher.InvokeAsync(() =>
            {
                if (!ReferenceEquals(_textureBuild, build) || build.IsCancellationRequested) return;
                _materials = materials;
                ApplyMaterials();
                SceneTexturesChanged?.Invoke();
            });
        }
        catch (OperationCanceledException) when (build.IsCancellationRequested)
        {
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            Trace.TraceError("Side scene textures: {0}", error);
        }
        finally
        {
            if (!Dispatcher.HasShutdownStarted)
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    if (ReferenceEquals(_textureBuild, build)) _textureBuild = null;
                    build.Dispose();
                });
            }
        }
    }

    private void ApplyMaterials()
    {
        for (var index = 0; index < _planes.Length; index++)
        {
            var textures = _planeVisibility[index] ? _materials?[index] : null;
            var material = _showConflicts ? textures?.Highlighted ?? textures?.Original : textures?.Original;
            _planes[index].Material = _planes[index].BackMaterial = material;
        }
    }

    private void SetPlaneGeometry()
    {
        _planes[0].Geometry = ImagePlane(_front);
        _planes[1].Geometry = ImagePlane(0);
        _planes[2].Geometry = ImagePlane(_back);
        if (_assembly?.Ground is not { IsValid: true } support)
        {
            _ground.Geometry = _groundLine.Geometry = null;
            return;
        }

        var left = (support.X1 - .5) * WidthInScene;
        var right = (support.X2 - .5) * WidthInScene;
        var leftY = (.5 - support.Y1) * _height;
        var rightY = (.5 - support.Y2) * _height;
        var rear = Math.Min(_back, -MinimumFloorHalfDepth);
        var near = Math.Max(_front, MinimumFloorHalfDepth);
        _ground.Geometry = Quad(new(left, leftY, rear), new(left, leftY, near),
            new(right, rightY, near), new(right, rightY, rear));

        // The narrow edge stays legible when the ground surface is viewed exactly from the front.
        var thickness = .002 * _height;
        const double edgeDepth = .001;
        _groundLine.Geometry = Quad(new(left, leftY + thickness, edgeDepth), new(left, leftY - thickness, edgeDepth),
            new(right, rightY - thickness, edgeDepth), new(right, rightY + thickness, edgeDepth));
    }

    private MeshGeometry3D ImagePlane(double z) => Quad(
        new(-WidthInScene / 2, _height / 2, z), new(-WidthInScene / 2, -_height / 2, z),
        new(WidthInScene / 2, -_height / 2, z), new(WidthInScene / 2, _height / 2, z));

    private void UpdateCamera()
    {
        if (_assembly is null || ActualWidth <= 1 || ActualHeight <= 1) return;
        var yaw = _frontView ? 0 : _yaw;
        var pitch = _frontView ? 0 : _pitch;
        var offset = new Vector3D(Math.Sin(yaw) * Math.Cos(pitch), Math.Sin(pitch), Math.Cos(yaw) * Math.Cos(pitch));
        var right = new Vector3D(Math.Cos(yaw), 0, -Math.Sin(yaw));
        var up = Vector3D.CrossProduct(offset, right);
        var hasGround = _assembly.Ground is { IsValid: true };
        var front = hasGround ? Math.Max(_front, MinimumFloorHalfDepth) : _front;
        var back = hasGround ? Math.Min(_back, -MinimumFloorHalfDepth) : _back;
        var aspect = ActualWidth / ActualHeight;
        var half = new Vector3D(WidthInScene / 2, _height / 2, (front - back) / 2);
        var distance = 4 * half.Length;
        var center = new Point3D(0, 0, (front + back) / 2);
        if (_authoredCamera is { } authored)
        {
            ThrowingGameCameraNavigation.Project(_camera, authored, center, 2 * half.Length);
            SortPlanes(Math.Cos(authored.Yaw) >= 0);
            return;
        }
        if (_inspection is { IsEmpty: false } focus)
        {
            half = new(focus.SizeX / 2, focus.SizeY / 2, focus.SizeZ / 2);
            center = focus.Location + half;
        }
        _camera.Width = Math.Max(.001, (_inspection.HasValue ? 2.34 : 2.22) * Math.Max(Extent(right), Extent(up) * aspect) * _zoom);
        _camera.Position = center + offset * distance;
        _camera.LookDirection = -offset * distance;
        _camera.UpDirection = up;
        _camera.NearPlaneDistance = .03 * distance;
        _camera.FarPlaneDistance = 3 * distance;
        SortPlanes(offset.Z >= 0);
        UpdatePlacementCursor();

        double Extent(Vector3D axis) => Math.Abs(axis.X) * half.X + Math.Abs(axis.Y) * half.Y + Math.Abs(axis.Z) * half.Z;
    }

    private void SortPlanes(bool fromFront)
    {
        if (_sortedFromFront == fromFront) return;
        _sortedFromFront = fromFront;
        // WPF's image materials have alpha, so add the farther cutouts first for the current view.
        _scene.Children.Clear();
        _scene.Children.Add(_ground);
        _scene.Children.Add(_groundLine);
        var layers = new List<(Model3D Model, double Depth)>
        {
            fromFront ? (_planes[2], _back) : (_planes[0], _front),
            (_planes[1], 0),
            fromFront ? (_planes[0], _front) : (_planes[2], _back)
        };
        if (_sceneActor is { } actor) layers.Add((actor, _sceneActorDepth));
        if (_sceneTarget is { } target) layers.Add((target, _sceneTargetDepth));
        layers.AddRange(_standModels.Select(model => (Model: (Model3D)model.Visual, Depth: model.Visual.Bounds.Location.Z + model.Visual.Bounds.SizeZ * .5)));
        if (!_placementPicking)
        {
            layers.Add((_shovelPlacement, _shovelDepth * WidthInScene));
            layers.Add((_enemyPlacement, _enemyDepth * WidthInScene));
        }
        foreach (var layer in layers.OrderBy(layer => fromFront ? layer.Depth : -layer.Depth))
            _scene.Children.Add(layer.Model);
    }

    private void BeginOrbit(object sender, MouseButtonEventArgs e)
    {
        var button = e.ChangedButton;
        if (_assembly is null || _drag is not null || button is not (MouseButton.Left or MouseButton.Right)
            || (_frontView && (!_placementPicking || button != MouseButton.Left))
            || (_authoredCamera is not null && !CanEditCamera) || !CaptureMouse()) return;
        if (_authoredCamera is not null) Focus();
        StartGesture(e.GetPosition(this), button);
        e.Handled = true;
    }

    private void EndOrbit(object sender, MouseButtonEventArgs e)
    {
        if (_drag is null || e.ChangedButton != _dragButton) return;
        FinishGesture(e.GetPosition(this));
        e.Handled = true;
    }

    private void Orbit(object sender, MouseEventArgs e) => MoveGesture(e.GetPosition(this));

    private void StartGesture(Point start, MouseButton button)
    {
        _drag = start;
        _dragButton = button;
        _orbitStarted = (!_placementPicking && _standPicked is null) || button == MouseButton.Right;
        UpdatePlacementCursor();
    }

    private void MoveGesture(Point current)
    {
        if (_drag is not { } previous || current == previous) return;
        var delta = current - previous;
        if (!_orbitStarted && !PassesDragThreshold(delta)) return;
        _orbitStarted = true;
        if (_frontView) return;
        _drag = current;
        if (_authoredCamera is { } camera)
        {
            EditCamera(ThrowingGameCameraPose.At(camera.Focus, camera.Yaw - delta.X * .009,
                camera.Pitch + delta.Y * .009, camera.Width));
            return;
        }
        _yaw = Math.IEEERemainder(_yaw - delta.X * .009, 2 * Math.PI);
        _pitch = Math.Clamp(_pitch + delta.Y * .009, -1.52, 1.52);
        UpdateCamera();
    }

    private void FinishGesture(Point release)
    {
        if (_drag is null) return;
        MoveGesture(release);
        var place = _placementPicking && _dragButton == MouseButton.Left && !_orbitStarted;
        var pickStand = _standPicked is not null && _dragButton == MouseButton.Left && !_orbitStarted;
        CancelGesture();
        if (place && PickPlacementPoint(release) is { } point)
            PlacementPicked?.Invoke(point.X, point.Y);
        else if (pickStand) PickStand(release);
    }

    private void CancelGesture()
    {
        ClearGesture();
        if (IsMouseCaptured) ReleaseMouseCapture();
    }

    private void ClearGesture()
    {
        _drag = null;
        _orbitStarted = false;
        UpdatePlacementCursor();
    }

    private static bool PassesDragThreshold(Vector delta) =>
        Math.Abs(delta.X) >= SystemParameters.MinimumHorizontalDragDistance
        || Math.Abs(delta.Y) >= SystemParameters.MinimumVerticalDragDistance;

    private void Zoom(object sender, MouseWheelEventArgs e)
    {
        if (_assembly is null) return;
        if (_authoredCamera is { } camera)
        {
            EditCamera(camera with { Width = Math.Clamp(camera.Width * Math.Exp(-e.Delta / 120d * .13), .001, 1e8) });
            e.Handled = true;
            return;
        }
        _zoom = Math.Clamp(_zoom * Math.Exp(-e.Delta / 120d * .14), .12, 6);
        UpdateCamera();
        e.Handled = true;
    }

    internal static PlaneMaterials[] BuildMaterials(BitmapSource frame, ThrowingGameSideSceneAssembly assembly,
        CancellationToken token, bool includeConflictOverlay = true)
    {
        var longest = Math.Max(frame.PixelWidth, frame.PixelHeight);
        if (longest > MaximumTextureSide)
        {
            var scale = MaximumTextureSide / (double)longest;
            frame = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
        }
        if (frame.Format != PixelFormats.Pbgra32)
            frame = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        var stride = width * sizeof(int);
        var source = new int[width * height];
        frame.CopyPixels(source, stride, 0);
        int[]?[] normal = new int[3][];
        int[]?[] highlighted = new int[3][];
        var maskWidth = assembly.Data.Width;
        var maskHeight = assembly.Data.Height;
        var hasConflicts = includeConflictOverlay && assembly.ConflictCount > 0;
        var repairs = new[]
        {
            ReadLayerRepair(assembly.Repairs.Middle, ThrowingGameSideRepairLayer.Middle),
            ReadLayerRepair(assembly.Repairs.Background, ThrowingGameSideRepairLayer.Background)
        };
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var row = y * width;
            var maskRow = (2 * y + 1) * maskHeight / (2 * height) * maskWidth;
            for (var x = 0; x < width; x++)
            {
                var cell = maskRow + (2 * x + 1) * maskWidth / (2 * width);
                var owner = assembly.Owners[cell];
                var pixel = row + x;
                CopyRepair(repairs[0], 1, cell, pixel, x, y);
                CopyRepair(repairs[1], 2, cell, pixel, x, y);
                if (owner == 0) continue;
                var index = owner - 1;
                var original = normal[index] ??= new int[source.Length];
                original[pixel] = source[pixel];
                if (!hasConflicts) continue;
                var overlay = highlighted[index] ??= new int[source.Length];
                overlay[pixel] = assembly.Conflicts[cell] == 0 ? source[pixel] : Highlight(source[pixel]);
            }
        }
        return [
            new(Texture(normal[0]), Texture(highlighted[0])),
            new(Texture(normal[1]), Texture(highlighted[1])),
            new(Texture(normal[2]), Texture(highlighted[2]))
        ];

        void CopyRepair(LayerRepair? repair, int plane, int cell, int index, int x, int y)
        {
            if (repair is null || repair.Cells[cell] == 0) return;
            var sample = (2 * y + 1) * repair.Height / (2 * height) * repair.Width + (2 * x + 1) * repair.Width / (2 * width);
            var value = repair.Pixels[sample];
            if ((value >>> 24) == 0) return;
            (normal[plane] ??= new int[source.Length])[index] = value;
            if (hasConflicts) (highlighted[plane] ??= new int[source.Length])[index] = value;
        }

        LayerRepair? ReadLayerRepair(string? path, ThrowingGameSideRepairLayer layer)
        {
            if (path is null) return null;
            try
            {
                var image = ThrowingGamePerspectiveRaster.ReadImage(path, MaximumTextureSide);
                var pixels = new int[image.PixelWidth * image.PixelHeight];
                new FormatConvertedBitmap(image, PixelFormats.Pbgra32, null, 0).CopyPixels(pixels, image.PixelWidth * 4, 0);
                return new(image.PixelWidth, image.PixelHeight, pixels, ThrowingGameSideRepair.HoleCells(assembly, layer));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or NotSupportedException)
            {
                Trace.TraceWarning("Side scene repair texture: {0}", error.GetType().Name);
                return null;
            }
        }

        Material? Texture(int[]? pixels)
        {
            if (pixels is null) return null;
            token.ThrowIfCancellationRequested();
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
            image.Freeze();
            var material = new DiffuseMaterial(new ImageBrush(image) { Stretch = Stretch.Fill });
            material.Freeze();
            return material;
        }
    }

    private sealed record LayerRepair(int Width, int Height, int[] Pixels, byte[] Cells);

    private static int Highlight(int pixel)
    {
        var alpha = (int)((uint)pixel >> 24);
        var red = (pixel >> 16) & 255;
        var green = (pixel >> 8) & 255;
        var blue = pixel & 255;
        // Keep the original alpha and tint only visible source pixels.
        return (alpha << 24) | ((red + 2 * alpha) / 3 << 16) | (green / 3 << 8) | blue / 3;
    }

    internal static MeshGeometry3D Quad(Point3D a, Point3D b, Point3D c, Point3D d)
    {
        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection([a, b, c, d]),
            TriangleIndices = new Int32Collection([0, 1, 2, 0, 2, 3]),
            TextureCoordinates = new PointCollection([new(0, 0), new(0, 1), new(1, 1), new(1, 0)])
        };
        mesh.Freeze();
        return mesh;
    }

    private static Material Matte(Color color)
    {
        var material = new DiffuseMaterial(new SolidColorBrush(color));
        material.Freeze();
        return material;
    }

    internal sealed record PlaneMaterials(Material? Original, Material? Highlighted);
}
