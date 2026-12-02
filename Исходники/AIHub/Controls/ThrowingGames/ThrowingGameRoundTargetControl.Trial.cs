using System.Diagnostics;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameRoundTargetControl
{
    private const ThrowingGameLauncherPlayback Playback = ThrowingGameLauncherPlayback.Combined;

    private void QueueSavedPlacement()
    {
        if (!IsLoaded || !Settings.Placed || (_scene is null && _sideContext?.TargetAnchor is null)) return;
        SetStatus(_sideContext is not null ? "SideCalculating" : "Calculating");
        _rebuild.Start();
    }

    private async Task PlaceAtTargetAsync()
    {
        _rebuild.Stop();
        if (_sideContext is { TargetAnchor: { } })
        {
            await PlaceSideTargetAsync();
            return;
        }
        if (_placementRequest is not null || _scene is not { } scene || _animation is not { } animation) return;
        _timer.Stop();
        _clock.Reset();
        _view.ShowTrail(null, default);
        RenderIdle();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _placementRequest = request;
        var launcher = _launcher;
        var shovel = _shovel;
        var source = _reference;
        var diameter = scene.ShovelLength * Settings.DiameterInShovels;
        var softness = Settings.CenterSoftness;
        var aim = source is null ? ThrowingGameLauncherViewport.CreateTarget(scene) : null;
        SetStatus("Calculating");
        RefreshActions();
        try
        {
            var result = await Task.Run(() =>
            {
                var reference = source ?? ThrowingGameLauncherFlight.Find(scene, aim!, animation, launcher, shovel, request.Token);
                var placement = ThrowingGameLauncherFlight.PlaceRoundTarget(scene, reference, shovel, diameter, softness, request.Token);
                return (Reference: reference, Placement: placement);
            }, request.Token);
            if (!ReferenceEquals(request, _placementRequest) || request.IsCancellationRequested) return;
            _reference = result.Reference;
            _placement = result.Placement;
            SetPlaced(_placement is not null);
            RenderImage();
            if (_placement is { } placed)
            {
                _view.ShowTrail(placed.Trial, _shovel.Center.ToPoint());
                if (placed.Trial.Result != ThrowingGameLauncherResult.Hit) SetStatus("PlacedUnreachable");
                else SetStatus("TrajectoryFound", placed.Trial.Angle, placed.ForceKgf);
            }
            else
            {
                _view.SetTarget(null);
                SetStatus("NoPlacement");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            Trace.TraceWarning("Throwing game round target placement: {0}.", error.GetType().Name);
            if (ReferenceEquals(request, _placementRequest)) SetStatus("PlacementFailed");
        }
        finally
        {
            if (ReferenceEquals(request, _placementRequest)) _placementRequest = null;
            RefreshActions();
        }
    }

    private void SetPlaced(bool placed)
    {
        if (Settings.Placed == placed) return;
        Settings = Settings with { Placed = placed };
        Changed?.Invoke();
    }

    private void PlayTrial()
    {
        if (_sidePlacement is null && (_placement is null || _animation is null)) return;
        _sample = 0;
        SetStatus(_sidePlacement is not null ? "SidePlaying" : "Playing");
        _clock.Restart();
        _timer.Start();
        RefreshActions();
        RenderTrial();
    }

    private void RenderIdle()
    {
        if (_sideCannon is { } cannon && _sideSettings is { } settings && _sideContext is not null)
            cannon.Render(settings, settings.Angle, -1, null, hideProjectile: false);
        if (_animation is not { } animation) return;
        var frame = animation.Sample(0, 0, Playback);
        _view.Update(frame, frame.ShovelPose, animation.ModelScale);
    }

    private void RenderTrial()
    {
        if (_sidePlacement is not null)
        {
            RenderSideTrial();
            return;
        }
        if (_placement is not { } placement || _animation is not { } animation) return;
        var flight = placement.Trial;
        var elapsed = _clock.Elapsed.TotalSeconds;
        var pose = animation.Sample(elapsed, flight.Angle, Playback, flight.Heading);
        var shovel = pose.ShovelPose;
        var release = animation.ReleaseTime(Playback);
        if (elapsed >= release && flight.Samples.Length > 0)
        {
            var samples = flight.Samples;
            while (_sample + 1 < samples.Length && samples[_sample + 1].Time <= elapsed - release) _sample++;
            shovel = samples[_sample].Pose;
        }
        _view.Update(pose, shovel, animation.ModelScale);
        if (elapsed < Math.Max(animation.Duration(Playback), release + flight.Time)) return;
        _timer.Stop();
        _clock.Stop();
        ReportTrial();
        RefreshActions();
    }

    private void ReportTrial()
    {
        if (_placement?.Trial is not { } trial) return;
        switch (trial.Result)
        {
            case ThrowingGameLauncherResult.Hit when trial.EmbedChance is { } chance:
                SetStatus("Embed", Settings.Points, chance * 100);
                break;
            case ThrowingGameLauncherResult.Hit:
                SetStatus("Hit", Settings.Points);
                break;
            case ThrowingGameLauncherResult.Obstacle:
                SetStatus("Blocked");
                break;
            case ThrowingGameLauncherResult.Short:
                SetStatus("Short");
                break;
            case ThrowingGameLauncherResult.Overshot:
                SetStatus("Overshot");
                break;
            default:
                SetStatus("Miss");
                break;
        }
    }

    private void StopStage()
    {
        _timer.Stop();
        _rebuild.Stop();
        _clock.Reset();
        _placementRequest?.Cancel();
        _placementRequest = null;
    }
}
