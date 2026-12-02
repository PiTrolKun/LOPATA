using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationControl
{
    private ThrowingGameCalibrationShotControl _shot = null!;
    private ThrowingGameCalibrationTrialSurface? _trialSurface;
    private ThrowingGameTrialSimulation? _trialSimulation;
    private Point3D _trialMannequinAnchor;
    private double _shotRadius;
    private readonly DispatcherTimer _trialTimer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.FromMilliseconds(16)
    };
    private readonly Stopwatch _trialClock = new();
    private string? _trialOutcome;
    internal IReadOnlyList<ThrowingGameTrialBall> TrialBalls => _trialSimulation?.Balls ?? [];
    internal bool HasTopSurface => _trialSurface?.Mesh is { TriangleCount: > 0 };

    internal void SetTrialSurface(ThrowingGameCalibrationTrialSurface? surface, ThrowingGameLayout layout,
        ThrowingGameSideObjectPlacement? placement = null)
    {
        var radius = surface is null ? 0 : layout.ShovelSize * surface.SpanV / (2 * layout.ViewHeight);
        var markers = surface is null ? null : ThrowingGameDirectedShotMarkers.Read(surface, layout, placement);
        if (surface is not null && _trialSurface?.HasSameGeometry(surface) == true && radius == _shotRadius
            && _trialLayout == layout && _directedMarkers == markers) return;
        ClearTrial();
        _trialSimulation = null;
        _trialSurface = surface;
        _trialLayout = layout;
        _shotRadius = radius;
        RefreshTopViews();
        if (surface is not null)
            _shot.SetHeightScale(Math.Max(surface.Scale * .75, radius * 3), surface.Metric);
        _shot.SetAvailability(surface is null ? ThrowingGameCalibrationShotAvailability.Unavailable
            : ThrowingGameCalibrationShotAvailability.Ready);
        SetDirectedSurface(surface, markers);
        UpdateTrialCalibration();
        RefreshTrialPreview();
    }

    private void InitializeTrial(Func<string, string> localize, System.Windows.Controls.Panel header)
    {
        _shot = new(localize);
        header.Children.Add(_shot);
        InitializeDirectedShot(localize, header);
        _shot.ModeChanged += enabled =>
        {
            if (enabled) _directed.SetMode(false);
            ChangeTrialMode();
            RefreshTrialPreview();
        };
        _shot.SetupChanged += _ => RefreshTrialPreview();
        _shot.FireRequested += FireTrial;
        _shot.ResetRequested += () =>
        {
            ClearTrial();
            RefreshTrialPreview();
        };
        _trialTimer.Tick += (_, _) => TickTrial();
        Loaded += (_, _) => StartTrialTimer();
        Unloaded += (_, _) =>
        {
            _trialTimer.Stop();
            _directedTimer.Stop();
        };
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) StartTrialTimer();
            else _trialTimer.Stop();
        };
    }

    private void PlaceOnFrame(double u, double v)
    {
        if (!StandActive || _directed.ModeEnabled) return;
        if (!_shot.ModeEnabled)
        {
            if (!_isTop) PlaceFeet(u, v);
            return;
        }
        _shot.PlacePoint(u, v);
    }

    private void FireTrial(ThrowingGameCalibrationShotSetup setup)
    {
        if (!StandActive || _trialSurface is not { } surface || setup.Start is not { } start
            || !surface.TryPick(start.X, start.Y, out var floor)) return;
        Point3D? aim = null;
        if (setup.Direction is { } direction && surface.TryAim(direction.X, direction.Y, out var target))
            aim = target;
        var speed = setup.Power * 2 * Math.Sqrt(9.81 * surface.Scale);
        var simulation = TrialSimulation(surface);
        if (!simulation.TryFire(floor, aim, setup.Height, speed, _shotRadius))
        {
            SetTrialOutcome(simulation.Balls.Count >= ThrowingGameTrialSimulation.MaximumBalls ? "OutcomeLimit" : null);
            if (_trialOutcome is null) _shot.RejectPoint();
            return;
        }
        SetTrialOutcome(null);
        _shot.MarkFired();
        RefreshTrialPreview();
        StartTrialTimer();
    }

    private void UpdateTrialCalibration()
    {
        if (_trialSurface is not { } surface) return;
        surface.TryAim(Pose.FootU, Pose.FootV, out _trialMannequinAnchor);
        if (_directed.ModeEnabled)
        {
            _trialSimulation?.RecheckContacts();
            RequestDirectedPreview();
        }
        else
        {
            if (_isTop) _trialSimulation?.RecheckContacts();
            else _trialSimulation?.UpdateCalibration(Pose);
            RefreshTrialPreview();
        }
        StartTrialTimer();
    }

    private ThrowingGameTrialContact? TrialContact(Point3D center, double radius)
    {
        var surface = _trialSurface!;
        var terrain = TrialTerrainContact(center, radius);
        var mannequin = _viewport.ContactMannequin(center, radius, _trialMannequinAnchor, PreviewPose,
            surface.Scale * .15, surface.IsSide, useSideDepth: UseSideDepth);
        return mannequin is { } figure && (terrain is null || figure.Depth > terrain.Value.Depth) ? figure : terrain;
    }

    private bool UseSideDepth => _trialSurface?.IsSide == true && _directed.ModeEnabled
        && _directedMarkers is { HasDepth: true };

    private ThrowingGameTrialContact? TrialTerrainContact(Point3D center, double radius) =>
        UseSideDepth ? _trialSurface!.ContactWithSideDepth(center, radius) : _trialSurface!.Contact(center, radius);

    private void StartTrialTimer()
    {
        if (!StandActive || _trialTimer.IsEnabled || !IsLoaded || !IsVisible || !TrialModeEnabled || _trialSimulation?.IsActive != true) return;
        _trialClock.Restart();
        _trialTimer.Start();
    }

    private void TickTrial()
    {
        if (!StandActive || _trialSimulation is not { } simulation || !TrialModeEnabled)
        {
            _trialTimer.Stop();
            return;
        }
        var seconds = _trialClock.Elapsed.TotalSeconds;
        _trialClock.Restart();
        simulation.Advance(seconds);
        if (_directed.ModeEnabled)
        {
            if (!_directed.TargetModeEnabled || !simulation.IsActive) QueueDirectedPreview();
        }
        else if (_trialOutcome != "OutcomeLimit" && simulation.Balls.LastOrDefault() is { } ball)
        {
            if (ball.Escaped) SetTrialOutcome("OutcomeEscaped");
            else if (ball.HasContact) SetTrialOutcome("OutcomeContact");
        }
        RefreshTrialPreview();
        if (!simulation.IsActive) _trialTimer.Stop();
    }

    private void ClearTrial()
    {
        _trialTimer.Stop();
        _trialSimulation?.Clear();
        SetTrialOutcome(null);
    }

    private bool TrialModeEnabled => _shot.ModeEnabled || _directed.ModeEnabled;

    private void ChangeTrialMode()
    {
        ClearTrial();
        _trialSimulation = null;
    }

    private ThrowingGameTrialSimulation TrialSimulation(ThrowingGameCalibrationTrialSurface surface)
    {
        var view = surface.IsSide ? ThrowingGamePerspective.Side : ThrowingGamePerspective.Top;
        var escapeDistance = (_directed.ModeEnabled ? 2 : 4) * Math.Max(surface.SpanX, surface.SpanV) + _shotRadius * 6;
        var useSideDepth = UseSideDepth;
        Func<Point3D, double, bool>? outsideScene = useSideDepth ? surface.IsOutsideWithSideDepth
            : _isTop || surface.SideAssembly is not null ? surface.IsOutside : null;
        return _trialSimulation ??= new(_directed.ModeEnabled ? new ThrowingGameCalibrationPose() : Pose,
            view, TrialContact, escapeDistance, gravityOrientation: _isTop ? TopGravity : null,
            outsideScene: outsideScene, useSideDepth: useSideDepth);
    }

    private void SetTrialOutcome(string? outcome)
    {
        if (_trialOutcome == outcome) return;
        _trialOutcome = outcome;
        _shot.SetOutcome(outcome);
    }

    private void RefreshTrialPreview() =>
        _viewport.SetTrialPreview(TrialModeEnabled, _trialSurface, _shot.Setup, TrialBalls, _shotRadius,
            _directed.ModeEnabled, _directedPreview);
}
