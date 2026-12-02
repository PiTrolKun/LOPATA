using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationViewport : Grid
{
    private static readonly Brush Shadow = FrozenBrush(Color.FromArgb(86, 8, 12, 22));
    private static readonly Pen PinOutline = FrozenPen(Color.FromArgb(235, 8, 12, 22), 3.5);
    private static readonly Pen PinLine = FrozenPen(Color.FromRgb(255, 214, 119), 1.5);
    private static readonly MaterialGroup WhiteShell = Shell(222, 233, 239);
    private static readonly MaterialGroup MidShell = Shell(141, 178, 199);
    private static readonly MaterialGroup Joints = Shell(42, 61, 82);
    private static readonly MaterialGroup Amber = Shell(245, 178, 68);
    private static readonly MeshGeometry3D Sphere = CreateSphere();
    private static readonly Model3DGroup Mannequin = CreateMannequin();

    private readonly BitmapSource _scene;
    private readonly Size _imageSize;
    private readonly Matrix3D _sceneCamera;
    private readonly ThrowingGameTerrainViewport _framing = new();
    private readonly Viewport3D _viewport = new() { IsHitTestVisible = false, ClipToBounds = true };
    private readonly OrthographicCamera _camera = new(new(0, 0, 16), new(0, 0, -1), new(0, 1, 0), 4)
    {
        NearPlaneDistance = .1,
        FarPlaneDistance = 32
    };
    private readonly Model3DGroup _model = new();
    private ThrowingGameCalibrationPose _pose = new();
    private Point? _panStart;

    internal ThrowingGameCalibrationViewport(BitmapSource scene, ThrowingGameTerrainCamera camera)
    {
        _scene = scene;
        _imageSize = new(scene.PixelWidth, scene.PixelHeight);
        _sceneCamera = ThrowingGameCalibrationProjection.SceneCamera(camera);
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.Cross;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        _model.Children.Add(Mannequin);
        var presentation = new Model3DGroup();
        presentation.Children.Add(new AmbientLight(Color.FromRgb(146, 151, 162)));
        presentation.Children.Add(new DirectionalLight(Color.FromRgb(226, 235, 245), new(.4, -.9, -1)));
        presentation.Children.Add(new DirectionalLight(Color.FromRgb(97, 111, 150), new(-.7, -.15, -.45)));
        presentation.Children.Add(_model);
        _viewport.Camera = _camera;
        _viewport.Children.Add(new ModelVisual3D { Content = presentation });
        Children.Add(_viewport);
        Children.Add(_trialOverlay = new(this) { IsHitTestVisible = false });
        LayoutUpdated += OnViewportLayout;
    }

    internal event Action<double, double>? PlacementRequested;

    internal Point? FootPoint
    {
        get
        {
            var bounds = SceneBounds;
            return bounds.IsEmpty ? null : GetFootPoint(bounds);
        }
    }

    private Rect SceneBounds => _framing.Bounds(RenderSize, _imageSize);

    internal void SetPose(ThrowingGameCalibrationPose pose)
    {
        if (_pose == pose) return;
        var footMoved = pose.FootU != _pose.FootU || pose.FootV != _pose.FootV;
        _pose = pose;
        UpdateProjection(reframe: false, redrawContact: footMoved);
    }

    internal bool TryPlaceAt(Point point)
    {
        var bounds = SceneBounds;
        if (bounds.IsEmpty || !bounds.Contains(point) || !new Rect(RenderSize).Contains(point)) return false;
        var u = Math.Clamp((point.X - bounds.X) / bounds.Width, 0, 1);
        var v = Math.Clamp((point.Y - bounds.Y) / bounds.Height, 0, 1);
        PlacementRequested?.Invoke(u, v);
        return true;
    }

    private void OnViewportLayout(object? sender, EventArgs args)
    {
        LayoutUpdated -= OnViewportLayout;
        UpdateProjection();
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        UpdateProjection();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        base.OnRender(drawing);
        if (Background is null) drawing.DrawRectangle(Brushes.Black, null, new Rect(RenderSize));
        var bounds = SceneBounds;
        if (bounds.IsEmpty) return;

        drawing.PushClip(new RectangleGeometry(bounds));
        drawing.DrawImage(_scene, bounds);
        DrawContact(drawing, GetFootPoint(bounds), ModelPixels(bounds));
        drawing.Pop();
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs args)
    {
        base.OnMouseLeftButtonDown(args);
        var point = args.GetPosition(this);
        if ((Keyboard.Modifiers & ModifierKeys.Control) != 0)
        {
            if (!SceneBounds.Contains(point) || !CaptureMouse()) return;
            _panStart = point;
            Cursor = Cursors.Hand;
        }
        else
        {
            if (!TryPlaceAt(point)) return;
            if (!TrialPicking) CaptureMouse();
        }
        Focus();
        args.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs args)
    {
        base.OnMouseMove(args);
        if (!IsMouseCaptured || args.LeftButton != MouseButtonState.Pressed) return;
        var point = args.GetPosition(this);
        if (_panStart is { } previous)
        {
            _framing.MoveBy(RenderSize, _imageSize, point - previous);
            _panStart = point;
            UpdateProjection();
        }
        else
        {
            TryPlaceAt(point);
        }
        args.Handled = true;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs args)
    {
        base.OnMouseLeftButtonUp(args);
        if (!IsMouseCaptured) return;
        if (_panStart is null) TryPlaceAt(args.GetPosition(this));
        ReleaseMouseCapture();
        args.Handled = true;
    }

    protected override void OnLostMouseCapture(MouseEventArgs args)
    {
        base.OnLostMouseCapture(args);
        _panStart = null;
        Cursor = Cursors.Cross;
    }

    protected override void OnMouseWheel(MouseWheelEventArgs args)
    {
        base.OnMouseWheel(args);
        if (!_framing.ZoomAt(RenderSize, _imageSize, args.GetPosition(this), args.Delta)) return;
        UpdateProjection();
        args.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs args)
    {
        base.OnKeyDown(args);
        if (TrialPicking) return;
        const double step = .01;
        var movement = args.Key switch
        {
            Key.Left => new Vector(-step, 0),
            Key.Right => new Vector(step, 0),
            Key.Up => new Vector(0, -step),
            Key.Down => new Vector(0, step),
            _ => default
        };
        if (movement == default) return;
        PlacementRequested?.Invoke(Math.Clamp(_pose.FootU + movement.X, 0, 1), Math.Clamp(_pose.FootV + movement.Y, 0, 1));
        args.Handled = true;
    }

    private void UpdateProjection(bool reframe = true, bool redrawContact = true)
    {
        var bounds = SceneBounds;
        if (bounds.IsEmpty) return;

        var foot = GetFootPoint(bounds);
        var pixels = ModelPixels(bounds);
        if (reframe)
        {
            _viewport.Clip = new RectangleGeometry(Rect.Intersect(bounds, new Rect(RenderSize)));
            _camera.Width = RenderSize.Width / pixels;
        }
        var transform = _trialSurface is { IsSide: false }
            ? ThrowingGameCalibrationProjection.MannequinRotation(_pose)
            : ThrowingGameCalibrationProjection.ObjectRotation(_pose);
        transform.Append(_trialSurface is not null ? TrialCamera(bounds) : _sceneCamera);
        transform.Translate(new((foot.X - RenderSize.Width / 2) / pixels, (RenderSize.Height / 2 - foot.Y) / pixels, 0));
        _model.Transform = new MatrixTransform3D(transform);
        if (reframe) _trialOverlay.InvalidateVisual();
        if (redrawContact) InvalidateVisual();
    }

    private Point GetFootPoint(Rect bounds) => new(bounds.X + _pose.FootU * bounds.Width, bounds.Y + _pose.FootV * bounds.Height);

    private static double ModelPixels(Rect bounds) => Math.Max(1, Math.Min(bounds.Width, bounds.Height) * .15);

    private void DrawContact(DrawingContext drawing, Point foot, double pixels)
    {
        const int segments = 24;
        var outline = new StreamGeometry();
        using (var path = outline.Open())
        {
            for (var index = 0; index < segments; index++)
            {
                var angle = 2 * Math.PI * index / segments;
                var vector = _sceneCamera.Transform(new Vector3D(Math.Cos(angle) * .27, 0, Math.Sin(angle) * .19));
                var point = foot + new Vector(vector.X * pixels, -vector.Y * pixels);
                if (index == 0) path.BeginFigure(point, true, true);
                else path.LineTo(point, true, false);
            }
        }
        drawing.DrawGeometry(Shadow, null, outline);
        drawing.DrawEllipse(null, PinOutline, foot, 5, 5);
        drawing.DrawEllipse(null, PinLine, foot, 5, 5);
    }
}
