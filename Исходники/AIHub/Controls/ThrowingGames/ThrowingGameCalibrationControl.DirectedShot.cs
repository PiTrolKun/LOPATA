using System.Windows.Controls;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed record ThrowingGameDirectedShotPreview(ThrowingGameDirectedShotMarkers Markers,
    Point3D? Aim, ThrowingGameTrialForecast? Forecast, Point3D? TargetCenter = null);

internal sealed partial class ThrowingGameCalibrationControl
{
    private ThrowingGameDirectedShotControl _directed = null!;
    private ThrowingGameLayout? _trialLayout;
    private ThrowingGameDirectedShotMarkers? _directedMarkers;
    private ThrowingGameDirectedShotPreview? _directedPreview;
    private ThrowingGameTargetShot? _targetShot;
    private readonly DispatcherTimer _directedTimer = new(DispatcherPriority.Background)
    {
        Interval = TimeSpan.FromMilliseconds(140)
    };

    private void InitializeDirectedShot(Func<string, string> localize, System.Windows.Controls.Panel header)
    {
        _directed = new(localize);
        header.Children.Add(_directed);
        _directed.ModeChanged += enabled =>
        {
            if (enabled) _shot.SetMode(false);
            ChangeTrialMode();
            _directedTimer.Stop();
            _directedPreview = null;
            _targetShot = null;
            UpdateSliders();
            RefreshPreview();
        };
        _directed.TargetModeChanged += _ =>
        {
            UpdateSliders();
            RefreshPreview();
        };
        _directed.SettingsChanged += _ => RequestDirectedPreview();
        _directed.FireRequested += FireDirectedShot;
        _directed.ResetRequested += () =>
        {
            ClearTrial();
            RequestDirectedPreview();
        };
        _directedTimer.Tick += (_, _) =>
        {
            _directedTimer.Stop();
            CalculateDirectedPreview();
        };
        Loaded += (_, _) => QueueDirectedPreview();
    }

    private void SetDirectedSurface(ThrowingGameCalibrationTrialSurface? surface, ThrowingGameDirectedShotMarkers? markers)
    {
        _directedPreview = null;
        _directedMarkers = markers;
        if (surface is not null)
            _directed.SetScale(Math.Max(surface.SpanX, surface.SpanV), surface.Metric, surface.IsSide);
        var availability = surface is null ? ThrowingGameDirectedShotAvailability.NoSurface
            : _directedMarkers is null ? ThrowingGameDirectedShotAvailability.NoMarkers
            : ThrowingGameDirectedShotAvailability.Ready;
        _directed.SetAvailability(availability);
        RequestDirectedPreview();
    }

    private void RequestDirectedPreview()
    {
        _targetShot = null;
        _directedPreview = _directedMarkers is { } markers ? new(markers, null, null) : null;
        if (_directed.ModeEnabled && _directedMarkers is not null)
        {
            if (_directed.TargetModeEnabled)
                _directed.SetTargetPreviewStatus(ThrowingGameTargetShotPreviewStatus.Calculating);
            else
                _directed.SetPreviewStatus("Calculating", fireEnabled: false);
        }
        RefreshTrialPreview();
        QueueDirectedPreview();
    }

    private void QueueDirectedPreview()
    {
        if (StandActive && _directed.ModeEnabled && _directedMarkers is not null && !_directedTimer.IsEnabled)
            _directedTimer.Start();
    }

    private void CalculateDirectedPreview()
    {
        if (!StandActive || !_directed.ModeEnabled || _trialSurface is not { } surface || _directedMarkers is not { } markers) return;
        var simulation = TrialSimulation(surface);
        if (_directed.TargetModeEnabled)
        {
            CalculateTargetPreview(surface, markers, simulation);
            return;
        }
        var settings = _directed.Settings;
        var launch = markers.Launch(surface, _shotRadius, settings.Power, new(settings.X, settings.Y, settings.Z),
            out var aim, up: _isTop ? TopGravity.Up : null);
        var forecast = launch is { } shot ? simulation.Predict(shot) : null;
        _directedPreview = new(markers, settings.Power > 0 ? aim : null, forecast);
        var status = launch is null ? "InvalidAim"
            : forecast is null ? "Limit"
            : forecast.FirstContact is not null ? "Hit"
            : forecast.Escaped ? "Exit" : "Flight";
        _directed.SetPreviewStatus(status, forecast is not null);
        RefreshTrialPreview();
    }

    private void FireDirectedShot(ThrowingGameDirectedShotSettings settings)
    {
        if (!StandActive || _trialSurface is not { } surface || _directedMarkers is not { } markers) return;
        var simulation = TrialSimulation(surface);
        if (_directed.TargetModeEnabled)
        {
            if (_targetShot is not { } shot
                || simulation.CheckTargetShot(shot.Launch, markers.Goal, shot.TargetCenter, TrialTerrainContact) is null
                || !simulation.TryFire(shot.Launch))
            {
                RequestDirectedPreview();
                return;
            }
        }
        else if (markers.Launch(surface, _shotRadius, settings.Power, new(settings.X, settings.Y, settings.Z),
            out _, up: _isTop ? TopGravity.Up : null) is not { } launch
            || !simulation.TryFire(launch))
        {
            _directed.SetPreviewStatus("Limit", fireEnabled: false);
            return;
        }
        RefreshTrialPreview();
        QueueDirectedPreview();
        StartTrialTimer();
    }

    private void CalculateTargetPreview(ThrowingGameCalibrationTrialSurface surface, ThrowingGameDirectedShotMarkers markers,
        ThrowingGameTrialSimulation simulation)
    {
        var full = simulation.Balls.Count >= ThrowingGameTrialSimulation.MaximumBalls;
        var origin = markers.Launch(surface, _shotRadius, 0, new(), out _, up: _isTop ? TopGravity.Up : null)!.Value;
        _targetShot = full ? null : simulation.FindTargetShot(origin, markers.Goal, surface.Scale, TrialTerrainContact);
        _directedPreview = new(markers, null, _targetShot?.Forecast, _targetShot?.TargetCenter);
        _directed.SetTargetPreviewStatus(_targetShot is null
            ? ThrowingGameTargetShotPreviewStatus.Blocked : ThrowingGameTargetShotPreviewStatus.Ready, full ? "Limit" : null);
        RefreshTrialPreview();
    }
}
