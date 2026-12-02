using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideSceneViewport
{
    private static readonly Material ShovelPin = Matte(Color.FromRgb(255, 195, 91));
    private static readonly Material OpponentPin = Matte(Color.FromRgb(114, 214, 255));
    private static readonly Material SelectedPin = Matte(Colors.White);
    private static readonly Material SliceGuide = Matte(Color.FromArgb(155, 237, 217, 153));
    private static readonly MeshGeometry3D PlacementPin = Extrude([new(-.13, 0), new(0, -.09), new(.13, 0), new(0, .09)], .09);
    private static readonly Model3DGroup ShovelModel = ThrowingGameProjectileModel.Create();
    private static readonly Lazy<Model3DGroup> OpponentModel = new(MakeOpponent);

    private readonly Model3DGroup _shovelPlacement = new();
    private readonly Model3DGroup _enemyPlacement = new();
    private readonly Model3DGroup _placementSlice = new();
    private readonly Viewport3D _placementOverlay = new() { Visibility = Visibility.Collapsed, IsHitTestVisible = false };
    private ThrowingGameImagePoint? _shovelMark;
    private ThrowingGameImagePoint? _enemyMark;
    private double _shovelDepth;
    private double _enemyDepth;
    private double _placementDepth;
    private bool _selectEnemy;
    private bool _placementPicking;

    internal event Action<double, double>? PlacementPicked;

    internal void SetPlacementMarkers(ThrowingGameImagePoint? shovel, ThrowingGameImagePoint? enemy, bool selectEnemy = false,
        double shovelDepth = 0, double enemyDepth = 0)
    {
        shovelDepth = FiniteDepth(shovelDepth);
        enemyDepth = FiniteDepth(enemyDepth);
        var changedDepth = _shovelDepth != shovelDepth || _enemyDepth != enemyDepth;
        if (_shovelMark == shovel && _enemyMark == enemy && _selectEnemy == selectEnemy && !changedDepth) return;
        _shovelMark = shovel;
        _enemyMark = enemy;
        _selectEnemy = selectEnemy;
        _shovelDepth = shovelDepth;
        _enemyDepth = enemyDepth;
        UpdatePlacementGeometry();
        if (changedDepth && !_placementPicking) RefreshPlacementSorting();
    }

    internal void SetPlacementPicking(bool picking, double depth = 0)
    {
        depth = FiniteDepth(depth);
        var changedMode = _placementPicking != picking;
        if (!changedMode && _placementDepth == depth) return;
        CancelGesture();
        _placementPicking = picking;
        _placementDepth = depth;
        UpdatePlacementSlice();
        if (!changedMode) return;
        _placementOverlay.Visibility = picking ? Visibility.Visible : Visibility.Collapsed;
        RefreshPlacementSorting();
        UpdatePlacementCursor();
        UpdatePlacementGeometry();
    }

    private void InitializePlacement()
    {
        // In placement mode the models share the camera, while their anchors remain visible over decor.
        var content = new Model3DGroup
        {
            Children = { new AmbientLight(Colors.White), _placementSlice, _shovelPlacement, _enemyPlacement }
        };
        _placementOverlay.Children.Add(new ModelVisual3D { Content = content });
        _placementOverlay.Camera = _camera;
        _placementOverlay.ClipToBounds = true;
        Children.Add(_placementOverlay);
    }

    private ThrowingGameImagePoint? PickPlacementPoint(Point location)
    {
        if (_assembly is null || ActualWidth <= 1 || ActualHeight <= 1 || _height <= 0 || !CanHitPlacementSlice()) return null;
        if (location.X < 0 || location.X > ActualWidth || location.Y < 0 || location.Y > ActualHeight) return null;
        var forward = _camera.LookDirection;
        forward.Normalize();
        var right = Vector3D.CrossProduct(forward, _camera.UpDirection);
        right.Normalize();
        var up = Vector3D.CrossProduct(right, forward);
        var unitsPerPixel = _camera.Width / ActualWidth;
        var ray = _camera.Position + right * ((location.X - ActualWidth / 2) * unitsPerPixel)
            + up * ((ActualHeight / 2 - location.Y) * unitsPerPixel);
        var travel = (_placementDepth * WidthInScene - ray.Z) / forward.Z;
        if (travel < _camera.NearPlaneDistance || travel > _camera.FarPlaneDistance) return null;
        var hit = ray + forward * travel;
        var u = .5 + hit.X / WidthInScene;
        var v = .5 - hit.Y / _height;
        const double tolerance = 1e-12;
        return u is >= -tolerance and <= 1 + tolerance && v is >= -tolerance and <= 1 + tolerance
            ? new(Math.Clamp(u, 0, 1), Math.Clamp(v, 0, 1)) : null;
    }

    private void UpdatePlacementCursor()
    {
        if (!_placementPicking) Cursor = _frontView ? null : Cursors.SizeAll;
        else if (_orbitStarted && !_frontView) Cursor = Cursors.SizeAll;
        else Cursor = CanHitPlacementSlice() ? Cursors.Cross : Cursors.No;
    }

    private bool CanHitPlacementSlice() => _camera.LookDirection.LengthSquared > 0
        && Math.Abs(_camera.LookDirection.Z) >= .025 * _camera.LookDirection.Length;

    private static double FiniteDepth(double depth) => double.IsFinite(depth * WidthInScene) ? depth : 0;

    private void RefreshPlacementSorting()
    {
        var fromFront = _sortedFromFront ?? true;
        _sortedFromFront = null;
        SortPlanes(fromFront);
    }

    private void UpdatePlacementSlice()
    {
        _placementSlice.Children.Clear();
        if (!_placementPicking || _height <= 0) return;
        var left = -WidthInScene / 2;
        var right = -left;
        var bottom = -_height / 2;
        var top = -bottom;
        var z = _placementDepth * WidthInScene;
        var stroke = .005 * Math.Min(WidthInScene, _height);
        AddStrip(left, bottom, right, bottom + stroke);
        AddStrip(left, top - stroke, right, top);
        AddStrip(left, bottom + stroke, left + stroke, top - stroke);
        AddStrip(right - stroke, bottom + stroke, right, top - stroke);

        void AddStrip(double x1, double y1, double x2, double y2) =>
            _placementSlice.Children.Add(Solid(Quad(new(x1, y2, z), new(x1, y1, z), new(x2, y1, z), new(x2, y2, z)), SliceGuide));
    }

    private void UpdatePlacementGeometry()
    {
        _shovelPlacement.Children.Clear();
        _enemyPlacement.Children.Clear();
        if (_height <= 0) return;
        if (_shovelMark is { X: >= 0 and <= 1, Y: >= 0 and <= 1 } shovel)
            _shovelPlacement.Children.Add(CreatePlacementMarker(false, _placementPicking && !_selectEnemy, shovel, _shovelDepth, _height));
        if (_enemyMark is { X: >= 0 and <= 1, Y: >= 0 and <= 1 } enemy)
            _enemyPlacement.Children.Add(CreatePlacementMarker(true, _placementPicking && _selectEnemy, enemy, _enemyDepth, _height));
    }

    internal static Model3DGroup CreatePlacementMarker(bool opponent, bool selected, ThrowingGameImagePoint position,
        double depth, double imageHeight) => CreatePlacementMarker(opponent, selected,
        new Point3D((position.X - .5) * WidthInScene, (.5 - position.Y) * imageHeight, depth * WidthInScene),
        .20 * imageHeight);

    internal static Model3DGroup CreatePlacementMarker(bool opponent, bool selected, Point3D anchor, double scale)
    {
        var transform = Matrix3D.Identity;
        transform.Scale(new(scale, scale, scale));
        transform.Translate(new(anchor.X, anchor.Y, anchor.Z));
        var pin = opponent ? OpponentPin : ShovelPin;
        return new Model3DGroup
        {
            Transform = new MatrixTransform3D(transform),
            Children = { opponent ? OpponentModel.Value : ShovelModel, Solid(PlacementPin, selected ? SelectedPin : pin) }
        };
    }

    private static Model3DGroup MakeOpponent()
    {
        var actor = new Model3DGroup
        {
            Transform = new ScaleTransform3D(.56, .56, .56),
            Children = { ThrowingGameCalibrationViewport.MannequinModel }
        };
        actor.Freeze();
        return actor;
    }

    private static GeometryModel3D Solid(MeshGeometry3D geometry, Material material) =>
        new(geometry, material) { BackMaterial = material };

    private static MeshGeometry3D Extrude(Point[] outline, double depth)
    {
        var mesh = new MeshGeometry3D();
        var count = outline.Length;
        foreach (var point in outline) mesh.Positions.Add(new(point.X, point.Y, depth / 2));
        foreach (var point in outline) mesh.Positions.Add(new(point.X, point.Y, -depth / 2));
        for (var index = 1; index < count - 1; index++)
        {
            Triangle(0, index, index + 1);
            Triangle(count, count + index + 1, count + index);
        }
        for (var index = 0; index < count; index++)
        {
            var next = (index + 1) % count;
            Triangle(index, index + count, next);
            Triangle(next, index + count, next + count);
        }
        mesh.Freeze();
        return mesh;

        void Triangle(int first, int second, int third)
        {
            mesh.TriangleIndices.Add(first);
            mesh.TriangleIndices.Add(second);
            mesh.TriangleIndices.Add(third);
        }
    }
}
