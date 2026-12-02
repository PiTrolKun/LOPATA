using System.Diagnostics;
using System.Windows.Automation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameRoundTargetControl
{
    private ThrowingGameCannonStageContext? _sideContext;
    private ThrowingGameCannonSettings? _sideSettings;
    private ThrowingGameSideSceneViewport? _sideView;
    private ThrowingGameCannonModel? _sideCannon;
    private ThrowingGameCannonTargetTrial? _sidePlacement;

    internal void SetSideContext(ThrowingGameCannonStageContext? context, ThrowingGameCannonSettings? settings, BitmapSource? face)
    {
        StopStage();
        _scene = null;
        _animation = null;
        _reference = null;
        _placement = null;
        _sidePlacement = null;
        _sideContext = context;
        _sideSettings = settings;
        if (context is not null && settings is { } shot)
        {
            _sideView ??= new ThrowingGameSideSceneViewport { MinHeight = 250 };
            AutomationProperties.SetAutomationId(_sideView, Prefix + "Viewport");
            _sideView.SetScene(context.Frame, context.Scene.Surface.SideAssembly!);
            _sideCannon = new(context.Scene, context.Appearance);
            _sideView.SetSceneActor(_sideCannon.Visual, context.Scene.Foot(shot).Z * _sideCannon.Units);
            _sideView.SetSceneTarget(null);
            _viewportHost.Content = _sideView;
        }
        else
        {
            _sideCannon = null;
            _viewportHost.Content = _view;
            _view.ShowPreview(0);
            _view.SetTarget(null);
        }
        _test.Content = T("SideTrial");
        SetAcceptedImage(face);
        RenderIdle();
        RenderImage();
        SetStatus(context?.TargetAnchor is null ? "SideNoScene" : "Unplaced");
        RefreshActions();
        QueueSavedPlacement();
    }

    private async Task PlaceSideTargetAsync()
    {
        if (_placementRequest is not null || _sideContext is not { TargetAnchor: { } anchor } context
            || _sideSettings is not { } settings) return;
        _timer.Stop();
        _clock.Reset();
        _sidePlacement = null;
        _sideView!.SetSceneTarget(null);
        RenderIdle();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _placementRequest = request;
        var diameter = context.Scene.ShovelLength * Settings.DiameterInShovels;
        var softness = Settings.CenterSoftness;
        SetStatus("SideCalculating");
        RefreshActions();
        try
        {
            var placement = await Task.Run(() => context.Scene.AimAtTarget(settings, context.Shovel,
                anchor, diameter, softness, request.Token), request.Token);
            if (!ReferenceEquals(request, _placementRequest) || request.IsCancellationRequested) return;
            _sidePlacement = placement;
            SetPlaced(true);
            RenderImage();
            _sideCannon!.Render(placement.Shot, placement.Shot.Angle, -1, null, hideProjectile: false, placement.Heading);
            if (placement.Flight.TargetContact is null) SetStatus("PlacedUnreachable");
            else SetStatus("SideTrajectoryFound", placement.Shot.Angle, placement.Shot.Power);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            Trace.TraceWarning("Throwing game cannon target placement: {0}.", error.GetType().Name);
            if (ReferenceEquals(request, _placementRequest)) SetStatus("SidePlacementFailed");
        }
        finally
        {
            if (ReferenceEquals(request, _placementRequest)) _placementRequest = null;
            RefreshActions();
        }
    }

    private void RenderSideTarget()
    {
        if (_sidePlacement is not { } placement || _sideView is not { } view || _sideCannon is not { } cannon) return;
        var target = placement.Target;
        var support = target.Center - new Vector3D(0, target.Radius * .65, 0);
        var transform = Matrix3D.Identity;
        transform.Scale(new(cannon.Units, cannon.Units, cannon.Units));
        var model = new Model3DGroup
        {
            Transform = new MatrixTransform3D(transform),
            Children =
            {
                ThrowingGameLauncherRig.Rod(placement.Anchor, support, target.Radius * .065, MountMaterial),
                MakeFace(target.Center, target.Normal, target.Radius, target.Thickness)
            }
        };
        view.SetSceneTarget(model, target.Center.Z * cannon.Units);
    }

    private void RenderSideTrial()
    {
        if (_sidePlacement is not { } placement || _sideCannon is not { } cannon) return;
        var elapsed = _clock.Elapsed.TotalSeconds;
        var flight = placement.Flight;
        var index = Math.Max(0, ThrowingGameStandSequence.SampleIndex(flight.Samples, elapsed, static sample => sample.Time));
        cannon.Render(placement.Shot, ThrowingGameCannon.BarrelAngleAt(placement.Shot.Angle, elapsed),
            elapsed, flight.Samples[index].Pose, flight.Exited && elapsed >= flight.Duration, placement.Heading);
        if (elapsed < Math.Max(.56, flight.Duration)) return;
        _timer.Stop();
        _clock.Stop();
        ReportSideTrial();
        RefreshActions();
    }

    private void ReportSideTrial()
    {
        if (_sidePlacement?.Flight is not { } flight) return;
        if (flight.TargetContact is not null)
        {
            if (flight.EmbedChance is { } chance) SetStatus("Embed", Settings.Points, chance * 100);
            else SetStatus("Hit", Settings.Points);
        }
        else SetStatus(flight.Contact is not null ? "Blocked" : "Miss");
    }
}
