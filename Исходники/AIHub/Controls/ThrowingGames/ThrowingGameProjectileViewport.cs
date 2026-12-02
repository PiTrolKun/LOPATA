using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;
using Cursors = System.Windows.Input.Cursors;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameProjectileViewport : Grid
{
    private const double InitialYaw = 0;
    private const double InitialPitch = .61;
    internal static readonly Matrix3D RestPose = ThrowingGameProjectileTrial.HorizontalReleasePose(ThrowingGameProjectileTrial.DefaultClearance);
    private readonly OrthographicCamera _camera = new() { UpDirection = new(0, 1, 0), NearPlaneDistance = .05, FarPlaneDistance = 32 };
    private readonly MatrixTransform3D _pose = new();
    private readonly TranslateTransform3D _centerPosition = new();
    private readonly Model3DGroup _body = new();
    private readonly Model3DGroup _guides = new();
    private readonly Model3DGroup _collider = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly Stopwatch _stopwatch = new();
    private readonly Model3DGroup _fixedCollider = ThrowingGameProjectileModel.Collider();
    private ThrowingGameProjectileTrial? _trial;
    private Point3D _center;
    private Point? _drag;
    private (Point Cursor, Point3D Center)? _centerDrag;
    private double _yaw = InitialYaw;
    private double _pitch = InitialPitch;
    private double _zoom = 1;
    private double _releaseClearance = ThrowingGameProjectileTrial.DefaultClearance;
    private Matrix3D _restPose = RestPose;
    private double _accumulated;
    private bool _spin;
    private TimeSpan _lastTick;

    internal ThrowingGameProjectileViewport()
    {
        Background = new SolidColorBrush(Color.FromRgb(32, 38, 48));
        Cursor = Cursors.SizeAll;
        _pose.Matrix = RestPose;
        ClipToBounds = true;
        MinHeight = 260;
        _body.Transform = _guides.Transform = _pose;
        var mark = new Model3DGroup { Transform = _centerPosition, Children = { ThrowingGameProjectileModel.CenterMark() } };
        _guides.Children.Add(mark);
        _guides.Children.Add(_collider);
        Children.Add(View([Floor(), _body], .67));
        Children.Add(View([_guides], .78));
        SetTextures(null, null);
        _timer.Tick += (_, _) => RenderFrame();
        SizeChanged += (_, _) => UpdateCamera();
        PreviewMouseLeftButtonDown += (_, args) =>
        {
            if (!CaptureMouse()) return;
            var cursor = args.GetPosition(this);
            if (CanEditCenter && IsOverCenter(cursor))
            {
                _centerDrag = (cursor, _center);
                Cursor = Cursors.Hand;
            }
            else _drag = cursor;
            args.Handled = true;
        };
        PreviewMouseLeftButtonUp += (_, args) =>
        {
            if (_drag is null && _centerDrag is null) return;
            ReleaseMouseCapture();
            args.Handled = true;
        };
        LostMouseCapture += (_, _) =>
        {
            _drag = null;
            _centerDrag = null;
            Cursor = Cursors.SizeAll;
        };
        PreviewMouseMove += (_, args) =>
        {
            var current = args.GetPosition(this);
            if (_centerDrag is { } start)
            {
                MoveCenter(start.Center, current - start.Cursor);
                args.Handled = true;
                return;
            }
            if (_drag is not { } last)
            {
                Cursor = CanEditCenter && IsOverCenter(current) ? Cursors.Hand : Cursors.SizeAll;
                return;
            }
            var delta = current - last;
            _drag = current;
            _yaw = Math.IEEERemainder(_yaw - delta.X * .009, 2 * Math.PI);
            _pitch = Math.Clamp(_pitch + delta.Y * .009, -.28, 1.48);
            UpdateCamera();
            args.Handled = true;
        };
        PreviewMouseWheel += (_, args) =>
        {
            if (CanEditCenter && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && IsOverCenter(args.GetPosition(this)))
            {
                EditCenter(ThrowingGameProjectileCenterConstraint.AdjustDepth(_center, .005 * args.Delta / 120d));
                args.Handled = true;
                return;
            }
            _zoom = Math.Clamp(_zoom * Math.Exp(-args.Delta / 120d * .14), .48, 3.5);
            UpdateCamera();
            args.Handled = true;
        };
        Unloaded += (_, _) => Stop();
    }

    internal event Action<ThrowingGameProjectileImpact>? Impact;
    internal event Action<double, bool>? InFlight;
    internal event Action<double, double, double, bool>? MotionObserved;
    internal event Action<ThrowingGameProjectilePoint>? CenterEdited;
    private bool CanEditCenter => !_spin && _trial?.Finished != false;

    internal void SetTextures(BitmapSource? metal, BitmapSource? wood, bool atlas = false)
    {
        var model = ThrowingGameProjectileModel.Create(metal, wood, atlas);
        _body.Children.Clear();
        _body.Children.Add(model);
    }

    internal void SetCenter(ThrowingGameProjectilePoint center)
    {
        _center = center.ToPoint();
        _centerPosition.OffsetX = _center.X;
        _centerPosition.OffsetY = _center.Y;
        _centerPosition.OffsetZ = _center.Z;
        if (!CanEditCenter)
        {
            Stop();
            UpdateCamera();
        }
    }

    internal void SetCollider(bool shown)
    {
        _collider.Children.Clear();
        if (shown) _collider.Children.Add(_fixedCollider);
    }

    internal void ResetView()
    {
        Stop();
        _yaw = InitialYaw;
        _pitch = InitialPitch;
        _zoom = 1;
        UpdateCamera();
    }

    internal void SetReleaseClearance(double clearance)
    {
        if (_releaseClearance == clearance) return;
        _releaseClearance = clearance;
        _restPose = ThrowingGameProjectileTrial.HorizontalReleasePose(clearance);
        Stop();
        UpdateCamera();
    }

    internal void Spin()
    {
        if (_spin) { Stop(); UpdateCamera(); return; }
        Stop();
        _spin = true;
        UpdateCamera();
        StartClock();
    }

    internal void StartDrop(ThrowingGameProjectileSettings settings, double angle, bool horizontalThrow = false)
    {
        Stop();
        _trial = new(settings, angle, clearance: _releaseClearance, horizontalThrow: horizontalThrow);
        _trial.Impact += value => Impact?.Invoke(value);
        _pose.Matrix = _trial.Pose;
        UpdateCamera();
        StartClock();
    }

    private void StartClock()
    {
        _accumulated = 0;
        _lastTick = TimeSpan.Zero;
        _stopwatch.Restart();
        _timer.Start();
    }

    private void Stop()
    {
        _timer.Stop();
        _stopwatch.Reset();
        _spin = false;
        _trial = null;
        _pose.Matrix = _restPose;
    }

    private void RenderFrame()
    {
        var now = _stopwatch.Elapsed;
        var dt = Math.Clamp((now - _lastTick).TotalSeconds, 0, .1);
        _lastTick = now;
        if (_spin)
        {
            var rotation = new Quaternion(new Vector3D(1, .7, .45), now.TotalSeconds * 96 % 360);
            var pose = _restPose;
            var pivot = pose.Transform(_center);
            pose.Translate(new(-pivot.X, -pivot.Y, -pivot.Z));
            pose.Rotate(rotation);
            pose.Translate(new(0, .86, 0));
            _pose.Matrix = pose;
            return;
        }
        if (_trial is not { } trial) return;
        _accumulated += dt;
        while (!trial.Finished)
        {
            // Spend more real time showing the impact while retaining the same physics time step.
            var speedDivisor = trial.SecondsAfterFirstImpact switch
            {
                null => 2,
                < ThrowingGameProjectileTrial.ImpactObservationSeconds => 4,
                _ => 1
            };
            var frameCost = ThrowingGameProjectileTrial.StepSeconds * speedDivisor;
            if (_accumulated < frameCost) break;
            trial.Step();
            _accumulated -= frameCost;
        }
        _pose.Matrix = trial.Pose;
        if (trial.SecondsAfterFirstImpact is null) InFlight?.Invoke(trial.AirTurn, trial.IsHorizontalThrow);
        else MotionObserved?.Invoke(trial.AirTurn, trial.PeakTurn, trial.PeakRebound, trial.Resting);
        if (trial.Finished)
        {
            _timer.Stop();
            _stopwatch.Stop();
        }
    }

    private void UpdateCamera()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        var extraHeight = Math.Sin((_trial?.StartInclination ?? 0) * Math.PI / 180);
        var clearance = _releaseClearance - .70;
        var travel = _trial?.EstimatedTravel ?? new Vector3D();
        var center = _spin ? new Point3D(0, .86, 0) : new Point3D(0, .43 + .5 * clearance + .29 * extraHeight, 0);
        center += travel * .55;
        var facing = new Vector3D(Math.Sin(_yaw) * Math.Cos(_pitch), Math.Sin(_pitch), Math.Cos(_yaw) * Math.Cos(_pitch));
        var span = _spin
            ? 2.2 * ThrowingGameProjectileGeometry.Hulls.SelectMany(hull => hull.Vertices()).Max(vertex => (vertex - _center).Length)
            : 1.32 + .90 * clearance + .55 * extraHeight;
        var fittedWidth = Math.Max(1.25, span) * Math.Max(1, ActualWidth / ActualHeight);
        _camera.Width = Math.Max(fittedWidth, 1.25 + 1.3 * travel.Length) * _zoom;
        _camera.Position = center + facing * 6;
        _camera.LookDirection = -facing * 6;
    }

    private bool IsOverCenter(Point cursor)
    {
        if (ActualWidth <= 0 || _camera.LookDirection.LengthSquared == 0) return false;
        var (right, up) = CameraAxes();
        var relative = _pose.Matrix.Transform(_center) - _camera.Position;
        var pixels = ActualWidth / _camera.Width;
        var screen = new Point(ActualWidth / 2 + Vector3D.DotProduct(relative, right) * pixels,
            ActualHeight / 2 - Vector3D.DotProduct(relative, up) * pixels);
        var hitRadius = Math.Max(12, ThrowingGameProjectileModel.CenterRadius * pixels + 5);
        return (screen - cursor).LengthSquared <= hitRadius * hitRadius;
    }

    internal void MoveCenter(Point3D start, System.Windows.Vector screenDelta)
    {
        if (ActualWidth <= 0 || _camera.LookDirection.LengthSquared == 0) return;
        var (right, up) = CameraAxes();
        var inverse = _pose.Matrix;
        inverse.Invert();
        var worldDelta = (right * screenDelta.X - up * screenDelta.Y) * (_camera.Width / ActualWidth);
        EditCenter(ThrowingGameProjectileCenterConstraint.Clamp(start + inverse.Transform(worldDelta)));
    }

    private void EditCenter(ThrowingGameProjectilePoint center)
    {
        if ((center.ToPoint() - _center).LengthSquared <= 1e-16) return;
        SetCenter(center);
        CenterEdited?.Invoke(center);
    }

    private (Vector3D Right, Vector3D Up) CameraAxes()
    {
        var forward = _camera.LookDirection;
        forward.Normalize();
        var right = Vector3D.CrossProduct(forward, _camera.UpDirection);
        right.Normalize();
        return (right, Vector3D.CrossProduct(right, forward));
    }

    private Viewport3D View(Model3D[] models, double light)
    {
        var ambient = (byte)(255 * light);
        var group = new Model3DGroup { Children = { new AmbientLight(Color.FromRgb(ambient, ambient, ambient)) } };
        if (light < 1) group.Children.Add(new DirectionalLight(Color.FromRgb(143, 143, 143), new(-.46, -.81, -.68)));
        foreach (var model in models) group.Children.Add(model);
        var view = new Viewport3D { Camera = _camera, ClipToBounds = true, IsHitTestVisible = false };
        view.Children.Add(new ModelVisual3D { Content = group });
        return view;
    }

    private static GeometryModel3D Floor()
    {
        var mesh = ThrowingGameSideSceneViewport.Quad(new(-3.2, 0, -.68), new(-3.2, 0, 1.55),
            new(2.1, 0, 1.55), new(2.1, 0, -.68));
        var material = new DiffuseMaterial(new SolidColorBrush(Color.FromRgb(63, 83, 91)));
        material.Freeze();
        return ThrowingGameProjectileModel.Surface(mesh, material);
    }
}
