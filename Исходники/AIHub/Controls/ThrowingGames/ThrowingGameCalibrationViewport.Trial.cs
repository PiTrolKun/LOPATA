using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationViewport
{
    private static readonly Brush LaunchFill = FrozenBrush(Color.FromRgb(255, 211, 123));
    private static readonly Brush AimFill = FrozenBrush(Color.FromRgb(166, 227, 254));
    private static readonly Pen AimLine = FrozenPen(Color.FromRgb(166, 227, 254), 1.5);
    private static readonly Brush BallFill = CreateBallBrush();
    private static readonly Brush BallShadow = CreateBallShadow();
    private readonly TrialOverlay _trialOverlay;
    private ThrowingGameCalibrationTrialSurface? _trialSurface;
    private BitmapSource? _sideTrialVisibility;
    private ThrowingGameCalibrationShotSetup _shotSetup = new();
    private IReadOnlyList<ThrowingGameTrialBall>? _trialBalls;
    private double _trialRadius;
    private bool _directedMode;
    private ThrowingGameDirectedShotPreview? _directedPreview;

    private bool TrialPicking { get; set; }

    internal void SetTrialPreview(bool enabled, ThrowingGameCalibrationTrialSurface? surface,
        ThrowingGameCalibrationShotSetup setup, IReadOnlyList<ThrowingGameTrialBall>? balls, double radius,
        bool directedMode, ThrowingGameDirectedShotPreview? directedPreview)
    {
        var surfaceChanged = !ReferenceEquals(surface, _trialSurface);
        var projectionChanged = TrialPicking != enabled || surfaceChanged;
        if (surfaceChanged) _sideTrialVisibility = CreateSideTrialVisibility(surface?.SideAssembly);
        TrialPicking = enabled;
        _trialSurface = surface;
        _shotSetup = setup;
        _trialBalls = balls;
        _trialRadius = radius;
        _directedMode = directedMode;
        _directedPreview = directedPreview;
        if (projectionChanged) UpdateProjection(reframe: false, redrawContact: false);
        _trialOverlay.InvalidateVisual();
    }

    private Matrix3D TrialCamera(Rect bounds)
    {
        var surface = _trialSurface!;
        var relativeScale = surface.Scale * .15 / ModelPixels(bounds);
        var x = bounds.Width / surface.SpanX * relativeScale;
        var v = bounds.Height / surface.SpanV * relativeScale;
        if (surface.IsSide)
        {
            var side = _sceneCamera;
            side.Scale(new Vector3D(x, v, 1));
            return side;
        }
        var vertical = _sceneCamera.Transform(new Vector3D(0, 1, 0));
        var height = Math.Min(x, v);
        return new(x, 0, 0, 0, vertical.X * height, vertical.Y * height, vertical.Z, 0,
            0, -v, 0, 0, 0, 0, 0, 1);
    }

    private void DrawTrial(DrawingContext drawing)
    {
        var bounds = SceneBounds;
        if (bounds.IsEmpty || _trialSurface is not { } surface) return;
        if (!TrialPicking)
        {
            if (!surface.IsSide) DrawGravity(drawing, bounds, surface);
            return;
        }
        var pixelsPerUnit = Math.Min(bounds.Width / surface.SpanX, bounds.Height / surface.SpanV);
        var clipToFrame = !surface.IsSide || surface.SideAssembly is not null;
        var spatialSide = surface.IsSide && _directedMode && _directedPreview is { Markers.HasDepth: true };
        if (clipToFrame) drawing.PushClip(new RectangleGeometry(bounds));
        var legacyMask = !spatialSide && PushForegroundVisibility(drawing, bounds);
        if (_directedMode)
        {
            if (_directedPreview is { } preview) DrawDirectedShot(drawing, bounds, surface, preview, pixelsPerUnit, spatialSide);
        }
        else if (_shotSetup.Start is { } start && surface.TryPick(start.X, start.Y, out var floor))
        {
            var launch = floor + TrialUp(surface) * (_shotSetup.Height + _trialRadius);
            var ground = ProjectDirected(bounds, surface, floor, floor.Y, pixelsPerUnit);
            var raised = ProjectDirected(bounds, surface, launch, floor.Y, pixelsPerUnit);
            drawing.DrawLine(PinLine, ground, raised);
            drawing.DrawEllipse(null, PinLine, ground, 5, 5);
            drawing.DrawEllipse(LaunchFill, PinOutline, raised, 4, 4);
            if (_shotSetup.Direction is { } direction)
                DrawAim(drawing, raised, OnImage(bounds, direction.X, direction.Y));
        }
        if (_trialBalls is not null)
        {
            foreach (var ball in _trialBalls)
            {
                if (ball.Escaped) continue;
                var point = ProjectDirected(bounds, surface, ball.Position, ball.Floor.Y, pixelsPerUnit);
                var radius = ball.Radius * bounds.Height / surface.SpanV;
                var ballMask = spatialSide && ball.Position.Z <= surface.SideForegroundZ
                    && PushForegroundVisibility(drawing, bounds);
                if (surface.TryGetTopGround(ball.Position.X, ball.Position.Z, out var floorHeight)
                    && ball.Position.Y >= floorHeight)
                {
                    // A vertical drop has no screen displacement in the overhead view. Its shadow still changes as it falls.
                    var clearance = Math.Max(0, ball.Position.Y - floorHeight - ball.Radius);
                    var lift = Math.Clamp(clearance / Math.Max(ball.Radius * 4, surface.Scale * .15), 0, 1);
                    var shadow = OnImage(bounds, ball.Position.X / surface.SpanX + .5,
                        ball.Position.Z / surface.SpanV + .5);
                    drawing.PushOpacity(1 - .45 * lift);
                    drawing.DrawEllipse(BallShadow, null, shadow, radius * (1.18 + lift), radius * (1.18 + lift));
                    drawing.Pop();
                }
                drawing.DrawEllipse(BallFill, null, point, radius, radius);
                if (ballMask) drawing.Pop();
            }
        }
        if (legacyMask) drawing.Pop();
        if (clipToFrame) drawing.Pop();
        DrawGravity(drawing, bounds, surface);
    }

    private bool PushForegroundVisibility(DrawingContext drawing, Rect bounds)
    {
        if (_sideTrialVisibility is not { } visibility) return false;
        drawing.PushOpacityMask(new ImageBrush(visibility) { Stretch = Stretch.Fill });
        // Anchor the mask to the full photograph even when only a small ball or flight segment is painted.
        drawing.DrawRectangle(System.Windows.Media.Brushes.Transparent, null, bounds);
        return true;
    }

    private static BitmapSource? CreateSideTrialVisibility(ThrowingGameSideSceneAssembly? assembly)
    {
        if (assembly is null || Array.IndexOf(assembly.Owners, (byte)1) < 0) return null;

        var width = assembly.Data.Width;
        var height = assembly.Data.Height;
        var stride = width * 4;
        var pixels = new byte[height * stride];
        for (var index = 0; index < assembly.Owners.Length; index++)
            pixels[index * 4 + 3] = assembly.Owners[index] == 1 ? (byte)0 : byte.MaxValue;

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private Vector3D TrialUp(ThrowingGameCalibrationTrialSurface surface)
    {
        if (!surface.IsSide) return _pose.Gravity?.Up ?? new Vector3D(0, 1, 0);
        return _directedMode ? new Vector3D(0, 1, 0)
            : ThrowingGameTrialSimulation.CalibratedUp(_pose, ThrowingGamePerspective.Side);
    }

    private static Point OnImage(Rect bounds, double u, double v) =>
        new(bounds.X + u * bounds.Width, bounds.Y + v * bounds.Height);

    private static void DrawAim(DrawingContext drawing, Point start, Point end)
    {
        var direction = end - start;
        if (direction.Length > 8)
        {
            direction.Normalize();
            var wing = new Vector(-direction.Y, direction.X) * 4;
            drawing.DrawLine(AimLine, start, end);
            drawing.DrawLine(AimLine, end, end - direction * 9 + wing);
            drawing.DrawLine(AimLine, end, end - direction * 9 - wing);
        }
        drawing.DrawEllipse(AimFill, PinOutline, end, 3, 3);
    }

    private static Brush CreateBallBrush()
    {
        var brush = new RadialGradientBrush
        {
            GradientOrigin = new Point(.28, .25),
            GradientStops =
            [
                new(Color.FromRgb(250, 252, 255), 0),
                new(Color.FromRgb(249, 163, 82), .38),
                new(Color.FromRgb(150, 52, 30), .83),
                new(Color.FromRgb(82, 30, 32), 1)
            ]
        };
        brush.Freeze();
        return brush;
    }

    private static Brush CreateBallShadow()
    {
        var brush = new RadialGradientBrush(Color.FromArgb(150, 0, 0, 0), Color.FromArgb(0, 0, 0, 0));
        brush.Freeze();
        return brush;
    }

    private sealed class TrialOverlay(ThrowingGameCalibrationViewport owner) : FrameworkElement
    {
        protected override void OnRender(DrawingContext drawing) => owner.DrawTrial(drawing);
    }
}
