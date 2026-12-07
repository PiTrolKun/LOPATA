using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Shapes;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using Point = System.Windows.Point;
using Vector = System.Windows.Vector;

namespace AIHub.Controls;

internal sealed class ScenarioTagPlanet
{
    private readonly MeshGeometry3D _mesh = ThrowingGameCalibrationViewport.CreateSphere(textured: true);
    private readonly GeometryModel3D _globe = new();
    private readonly OrthographicCamera _camera = new(new Point3D(0, 0, 5),
        new Vector3D(0, 0, -1), new Vector3D(0, 1, 0), 2.28);
    private readonly AxisAngleRotation3D _longitude = new(new Vector3D(0, 1, 0), 0);
    private readonly AxisAngleRotation3D _latitude = new(new Vector3D(1, 0, 0), 0);
    private readonly TranslateTransform _shadowPosition = new();
    private ScenarioTagPlanetTexture? _maps;
    private double _zoom = 1;
    private bool _rightSide;

    internal Viewport3D View { get; }
    internal Ellipse GroundShadow { get; } = new()
    {
        HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
        VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed
    };
    internal bool IsZoomed => _zoom > 1;
    internal Point ProjectionCenter { get; private set; }
    internal double PitchDegrees => _latitude.Angle;
    internal IReadOnlyList<ScenarioTagPlanetTexture.Tag> Tags => _maps?.Tags ?? [];

    internal ScenarioTagPlanet()
    {
        _globe.Geometry = _mesh;
        var transform = new Transform3DGroup();
        transform.Children.Add(new RotateTransform3D(_longitude));
        transform.Children.Add(new RotateTransform3D(_latitude));
        _globe.Transform = transform;
        var scene = new Model3DGroup();
        scene.Children.Add(new AmbientLight(Color.FromRgb(171, 171, 171)));
        scene.Children.Add(new DirectionalLight(Colors.White, new Vector3D(.22, -.8, -.63)));
        scene.Children.Add(_globe);
        View = new Viewport3D { Camera = _camera, ClipToBounds = true, IsHitTestVisible = false };
        View.Children.Add(new ModelVisual3D { Content = scene });
        GroundShadow.RenderTransform = _shadowPosition;
        View.SizeChanged += (_, _) => Resize();
    }

    internal void UpdateTexture(IReadOnlyList<ScenarioNavigationTag> tags, Func<string, string> localize, bool dark)
    {
        _maps = new(tags, localize, dark);
        _globe.Material = Material(_maps.Image);
        GroundShadow.Fill = ShadowBrush(dark);
    }

    internal void Orient(double yaw, double pitch)
    {
        _longitude.Angle = yaw * 180 / Math.PI;
        _latitude.Angle = pitch * 180 / Math.PI;
    }

    internal (double Yaw, double Pitch) Focus(ScenarioTagPlanetTexture.Tag tag, double zoom)
    {
        Zoom(zoom);
        var centerX = tag.Area.Left + tag.Area.Width / 2;
        var centerY = tag.Area.Top + tag.Area.Height / 2;
        return (-2 * Math.PI * centerX / ScenarioTagPlanetTexture.Width,
            Math.PI * (.5 - centerY / ScenarioTagPlanetTexture.Height));
    }

    internal void ZoomBy(int delta) => Zoom(_zoom * Math.Pow(1.24, delta / 120d));

    internal void ShowOverview() => Zoom(1);

    internal void PlaceBesideCards(bool rightSide)
    {
        _rightSide = rightSide;
        Resize();
    }

    internal ScenarioTagPlanetTexture.Tag? Hit(Point point)
    {
        if (_maps is null || !new Rect(View.RenderSize).Contains(point)) return null;
        RayMeshGeometry3DHitTestResult? nearest = null;
        VisualTreeHelper.HitTest(View, null, result =>
        {
            if (result is RayMeshGeometry3DHitTestResult hit && ReferenceEquals(hit.ModelHit, _globe)
                && (nearest is null || hit.DistanceToRayOrigin < nearest.DistanceToRayOrigin))
                nearest = hit;
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(point));
        if (nearest is not { } surface) return null;
        var uv = _mesh.TextureCoordinates;
        var texture = (Vector)uv[surface.VertexIndex1] * surface.VertexWeight1
            + (Vector)uv[surface.VertexIndex2] * surface.VertexWeight2
            + (Vector)uv[surface.VertexIndex3] * surface.VertexWeight3;
        var position = new Point(texture.X * ScenarioTagPlanetTexture.Width, texture.Y * ScenarioTagPlanetTexture.Height);
        return _maps.Tags.FirstOrDefault(tag => tag.Area.Contains(position)
            || tag.Area.Contains(new Point(position.X - ScenarioTagPlanetTexture.Width, position.Y))
            || tag.Area.Contains(new Point(position.X + ScenarioTagPlanetTexture.Width, position.Y)));
    }

    private void Zoom(double value)
    {
        _zoom = Math.Clamp(value, 1, 5);
        Resize();
    }

    private void Resize()
    {
        var width = View.ActualWidth;
        var height = View.ActualHeight;
        if (width <= 0 || height <= 0) return;
        var slotWidth = _rightSide ? width / 2 : width;
        ProjectionCenter = new Point(width - slotWidth / 2, height / 2);
        var radius = Math.Min(slotWidth, height) * _zoom / 2.28;
        _camera.Width = width / radius;
        _camera.Position = new Point3D((width / 2 - ProjectionCenter.X) / radius, 0, 5);
        var shadowTop = ProjectionCenter.Y + radius * 1.024;
        GroundShadow.Visibility = shadowTop < height ? Visibility.Visible : Visibility.Collapsed;
        if (GroundShadow.Visibility == Visibility.Collapsed) return;

        // Keep the shadow on the floor when only the sphere rotates.
        GroundShadow.Width = radius * 1.48;
        GroundShadow.Height = radius * .10;
        _shadowPosition.X = ProjectionCenter.X + radius * .035 - GroundShadow.Width / 2;
        _shadowPosition.Y = shadowTop;
    }

    private static RadialGradientBrush ShadowBrush(bool dark)
    {
        var brush = new RadialGradientBrush();
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)183 : (byte)93, 0, 0, 0), 0));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)125 : (byte)58, 0, 0, 0), .36));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(dark ? (byte)43 : (byte)22, 0, 0, 0), .73));
        brush.GradientStops.Add(new GradientStop(Color.FromArgb(0, 0, 0, 0), 1));
        brush.Freeze();
        return brush;
    }

    private static DiffuseMaterial Material(ImageSource texture)
    {
        var material = new DiffuseMaterial(new ImageBrush(texture));
        material.Freeze();
        return material;
    }
}
