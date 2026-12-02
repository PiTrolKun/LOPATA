using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGamePartViewport : Border
{
    private static readonly Material BoxSurface = ThrowingGameLauncherRig.Surface(93, 154, 197, 15);
    private static readonly Material SphereSurface = ThrowingGameLauncherRig.Surface(138, 157, 213, 24);
    private static readonly Material CylinderSurface = ThrowingGameLauncherRig.Surface(100, 177, 154, 19);
    private static readonly Material WedgeSurface = ThrowingGameLauncherRig.Surface(165, 133, 188, 12);
    private static readonly Material SelectedSurface = ThrowingGameLauncherRig.Surface(255, 190, 71, 23);
    private static readonly Rect ImageBounds = new(0, 0, 1, 1);
    private static readonly Material GridSurface = ThrowingGameLauncherRig.Surface(59, 78, 99, 2);
    private static readonly Material XSurface = ThrowingGameLauncherRig.Surface(133, 78, 85, 2);
    private static readonly Material ZSurface = ThrowingGameLauncherRig.Surface(69, 108, 151, 2);
    private static readonly Rect3D EmptyViewBounds = new(-.2, 0, -.2, .4, .18, .4);
    private readonly Action<int> _selectPrimitive;
    private readonly Func<string, BitmapSource?>? _texture;
    private readonly OrthographicCamera _camera = new();
    private readonly Model3DGroup _shapes = new();
    private readonly Model3DGroup _guides = new();
    private readonly Model3DGroup _selection = new();
    private readonly Viewport3D _viewport;
    private readonly Dictionary<GeometryModel3D, int> _indices = new();
    private ThrowingGamePartPrimitive[] _shown = [];
    private bool[] _textured = [];
    private Rect3D _bounds = EmptyViewBounds;
    private int _selected = -1;
    private Point? _press;
    private Point _lastPosition;
    private bool _orbiting;
    private double _yaw;
    private double _pitch;
    private double _zoom;

    internal ThrowingGamePartViewport(Action<int> selectPrimitive, Func<string, BitmapSource?>? texture = null)
    {
        _selectPrimitive = selectPrimitive;
        _texture = texture;
        MinHeight = 250;
        ClipToBounds = true;
        Cursor = Cursors.SizeAll;
        Background = new SolidColorBrush(Color.FromRgb(28, 37, 49));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        SetResourceReference(BorderBrushProperty, "LineBrush");
        AutomationProperties.SetAutomationId(this, "ThrowingGames.Parts.Preview");

        var root = new Model3DGroup
        {
            Children =
            {
                new AmbientLight(Color.FromRgb(147, 147, 147)),
                new DirectionalLight(Colors.White, new(-.48, -.82, -.64)),
                new DirectionalLight(Color.FromRgb(86, 100, 125), new(.40, -.20, .84)),
                _guides, _shapes, _selection
            }
        };
        _viewport = new Viewport3D { Camera = _camera, ClipToBounds = true };
        _viewport.Children.Add(new ModelVisual3D { Content = root });
        Child = _viewport;
        _viewport.SizeChanged += (_, _) => UpdateCamera();
        PreviewMouseLeftButtonDown += StartOrbit;
        PreviewMouseLeftButtonUp += EndOrbit;
        PreviewMouseMove += Orbit;
        PreviewMouseWheel += Zoom;
        LostMouseCapture += (_, _) => _press = null;
        UpdateGuides();
        ResetView();
    }

    internal void Show(ThrowingGamePartPrimitive[] primitives, int selectedIndex)
    {
        if (primitives.SequenceEqual(_shown))
        {
            if (_selected != selectedIndex)
            {
                SelectAppearance(_selected, false);
                _selected = selectedIndex;
                SelectAppearance(_selected, true);
                UpdateSelectionOutline();
            }
            return;
        }

        _shown = [.. primitives];
        _textured = new bool[primitives.Length];
        _selected = selectedIndex;
        _shapes.Children.Clear();
        _indices.Clear();
        for (var index = 0; index < _shown.Length; index++)
        {
            var primitive = _shown[index];
            var mesh = ThrowingGamePartMesh.Geometry(primitive.Shape, primitive.TexturePerFace);
            var model = new GeometryModel3D(mesh, Surface(primitive.Shape))
            {
                Transform = new MatrixTransform3D(ThrowingGamePartMesh.Transform(primitive))
            };
            _indices.Add(model, index);
            _shapes.Children.Add(model);
        }

        var bounds = _shapes.Bounds;
        _bounds = bounds.IsEmpty ? EmptyViewBounds : bounds;
        RefreshTextures();
        UpdateGuides();
        UpdateCamera();
    }

    internal void ResetView() => SetView(.64, .48);
    internal void TopView() => SetView(0, Math.PI / 2);
    internal void SideView() => SetView(Math.PI / 2, 0);

    protected override AutomationPeer OnCreateAutomationPeer() => new PreviewPeer(this);

    internal void RefreshTextures()
    {
        var materials = new Dictionary<BitmapSource, Material>();
        for (var index = 0; index < _shown.Length; index++)
        {
            var primitive = _shown[index];
            var model = (GeometryModel3D)_shapes.Children[index];
            if (primitive.TextureFile is { } file && _texture?.Invoke(file) is { } source)
            {
                if (!materials.TryGetValue(source, out var material))
                {
                    material = TextureSurface(source);
                    materials.Add(source, material);
                }
                model.Material = material;
                _textured[index] = true;
            }
            else
            {
                _textured[index] = false;
                SelectAppearance(index, index == _selected);
            }
        }
        UpdateSelectionOutline();
    }

    internal static Material TextureSurface(BitmapSource source)
    {
        if (!source.IsFrozen) source = (BitmapSource)source.GetCurrentValueAsFrozen();

        var design = new DrawingGroup();
        using (var context = design.Open())
        {
            context.DrawRectangle(Brushes.LightSlateGray, null, ImageBounds);
            context.DrawImage(source, ImageBounds);
        }
        var material = new DiffuseMaterial(new DrawingBrush(design));
        material.Freeze();
        return material;
    }

    private void SelectAppearance(int index, bool selected)
    {
        if (index >= 0 && index < _shown.Length && !_textured[index] && _shapes.Children[index] is GeometryModel3D model)
            model.Material = selected ? SelectedSurface : Surface(_shown[index].Shape);
    }

    private void UpdateSelectionOutline()
    {
        _selection.Children.Clear();
        if (_selected < 0 || _selected >= _shown.Length || !_textured[_selected]) return;

        var primitive = _shown[_selected];
        var transform = ThrowingGamePartMesh.Transform(primitive);
        var shortest = Math.Min(primitive.SizeX, Math.Min(primitive.SizeY, primitive.SizeZ));
        var longest = Math.Max(primitive.SizeX, Math.Max(primitive.SizeY, primitive.SizeZ));
        var radius = Math.Min(.1 * shortest, .007 * longest);
        var corners = new Point3D[8];
        for (var index = 0; index < corners.Length; index++)
            corners[index] = transform.Transform(new Point3D((index & 1) - .5, ((index >> 1) & 1) - .5, ((index >> 2) & 1) - .5));
        for (var index = 0; index < corners.Length; index++)
        {
            for (var axis = 1; axis <= 4; axis *= 2)
            {
                if ((index & axis) == 0)
                    _selection.Children.Add(ThrowingGameLauncherRig.Rod(corners[index], corners[index | axis], radius, SelectedSurface));
            }
        }
    }

    internal static Material Surface(ThrowingGamePartShape shape) => shape switch
    {
        ThrowingGamePartShape.Sphere => SphereSurface,
        ThrowingGamePartShape.Cylinder => CylinderSurface,
        ThrowingGamePartShape.Wedge => WedgeSurface,
        _ => BoxSurface
    };

    private void SetView(double yaw, double pitch)
    {
        _yaw = yaw;
        _pitch = pitch;
        _zoom = 1;
        UpdateCamera();
    }

    private void StartOrbit(object sender, MouseButtonEventArgs args)
    {
        if (!CaptureMouse()) return;
        _lastPosition = args.GetPosition(_viewport);
        _press = _lastPosition;
        _orbiting = false;
        args.Handled = true;
    }

    private void Orbit(object sender, MouseEventArgs args)
    {
        if (_press is not { } start) return;
        var cursor = args.GetPosition(_viewport);
        if (!_orbiting && Math.Abs(cursor.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(cursor.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;

        var offset = cursor - _lastPosition;
        _lastPosition = cursor;
        _orbiting = true;
        _yaw = Math.IEEERemainder(_yaw - offset.X * .009, 2 * Math.PI);
        _pitch = Math.Clamp(_pitch + offset.Y * .009, -1.55, 1.55);
        UpdateCamera();
        args.Handled = true;
    }

    private void EndOrbit(object sender, MouseButtonEventArgs args)
    {
        if (_press is null) return;
        var cursor = args.GetPosition(_viewport);
        var click = !_orbiting;
        ReleaseMouseCapture();
        _press = null;
        if (click) Pick(cursor);
        args.Handled = true;
    }

    private void Pick(Point cursor)
    {
        if (!new Rect(_viewport.RenderSize).Contains(cursor)) return;

        var distance = double.PositiveInfinity;
        var index = -1;
        VisualTreeHelper.HitTest(_viewport, null, result =>
        {
            if (result is RayMeshGeometry3DHitTestResult hit && hit.ModelHit is GeometryModel3D model
                && _indices.TryGetValue(model, out var item) && hit.DistanceToRayOrigin < distance)
            {
                index = item;
                distance = hit.DistanceToRayOrigin;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(cursor));
        if (index >= 0) _selectPrimitive(index);
    }

    private void Zoom(object sender, MouseWheelEventArgs args)
    {
        _zoom = Math.Clamp(_zoom * Math.Exp(-args.Delta / 120d * .14), .05, 5);
        UpdateCamera();
        args.Handled = true;
    }

    private void UpdateCamera()
    {
        if (_viewport.ActualWidth <= 0 || _viewport.ActualHeight <= 0) return;
        var (sinYaw, cosYaw) = Math.SinCos(_yaw);
        var (sinPitch, cosPitch) = Math.SinCos(_pitch);
        var facing = new Vector3D(sinYaw * cosPitch, sinPitch, cosYaw * cosPitch);
        var right = new Vector3D(cosYaw, 0, -sinYaw);
        var up = Vector3D.CrossProduct(facing, right);
        var size = new Vector3D(_bounds.SizeX, _bounds.SizeY, _bounds.SizeZ);
        var center = _bounds.Location + size * .5;
        var distance = size.Length * 4;
        _camera.Width = Math.Max(Project(right), Project(up) * _viewport.ActualWidth / _viewport.ActualHeight) * 1.23 * _zoom;
        _camera.Position = center + facing * distance;
        _camera.LookDirection = -facing;
        _camera.UpDirection = up;
        _camera.NearPlaneDistance = .001;
        _camera.FarPlaneDistance = distance * 3;

        double Project(Vector3D axis) => Math.Abs(axis.X) * size.X + Math.Abs(axis.Y) * size.Y + Math.Abs(axis.Z) * size.Z;
    }

    private void UpdateGuides()
    {
        _guides.Children.Clear();
        const int halfLines = 10;
        var span = Math.Max(_bounds.SizeY, Math.Max(_bounds.SizeX, _bounds.SizeZ));
        var baseStep = span / 10;
        var decade = Math.Pow(10, Math.Floor(Math.Log10(baseStep)));
        var multiplier = (baseStep / decade) switch { <= 1 => 1, <= 2 => 2, <= 5 => 5, _ => 10 };
        var step = decade * multiplier;
        var row = Math.Round((_bounds.X + _bounds.SizeX * .5) / step);
        var column = Math.Round((_bounds.Z + _bounds.SizeZ * .5) / step);
        var left = (row - halfLines) * step;
        var right = (row + halfLines) * step;
        var front = (column - halfLines) * step;
        var back = (column + halfLines) * step;
        var narrow = .015 * step;
        var axis = .027 * step;
        var grid = new MeshGeometry3D();
        var xAxis = new MeshGeometry3D();
        var zAxis = new MeshGeometry3D();
        for (var index = -halfLines; index <= halfLines; index++)
        {
            var x = (row + index) * step;
            var z = (column + index) * step;
            if (x == 0) Strip(zAxis, -axis, axis, front, back);
            else Strip(grid, x - narrow, x + narrow, front, back);
            if (z == 0) Strip(xAxis, left, right, -axis, axis);
            else Strip(grid, left, right, z - narrow, z + narrow);
        }

        AddGuide(grid, GridSurface);
        AddGuide(xAxis, XSurface);
        AddGuide(zAxis, ZSurface);
    }

    private static void Strip(MeshGeometry3D mesh, double left, double right, double front, double back)
    {
        var index = mesh.Positions.Count;
        mesh.Positions.Add(new(left, 0, front));
        mesh.Positions.Add(new(left, 0, back));
        mesh.Positions.Add(new(right, 0, back));
        mesh.Positions.Add(new(right, 0, front));
        ThrowingGamePartMesh.Triangle(mesh, index, index + 1, index + 2);
        ThrowingGamePartMesh.Triangle(mesh, index, index + 2, index + 3);
    }

    private void AddGuide(MeshGeometry3D mesh, Material material)
    {
        if (mesh.Positions.Count == 0) return;
        mesh.Freeze();
        _guides.Children.Add(new GeometryModel3D(mesh, material) { BackMaterial = material });
    }

    private sealed class PreviewPeer(ThrowingGamePartViewport owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(ThrowingGamePartViewport);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
    }
}
