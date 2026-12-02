using System.Diagnostics;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameStandControl
{
    private readonly ThrowingGameLauncherAnimation? _animation;
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private CancellationTokenSource? _calculation;
    private ThrowingGameStandTrial? _lastTrial;
    private ThrowingGameStandSequence? _sequence;

    private bool Busy => _calculation is not null || _timer.IsEnabled;
    internal ThrowingGameStandTrial? LastTrial => _lastTrial;
    internal int? LastAim { get; private set; }
    internal ThrowingGameStandInstance[] CameraInstances => _instances;
    internal ThrowingGameLauncherScene CameraScene => _scene!;
    internal ThrowingGameLauncherAnimation CameraAnimation => _animation!;
    internal ThrowingGameLauncherViewport CreateCameraView() => _createCameraView!();
    internal ThrowingGameSideStandView CreateSideCameraView()
    {
        var view = _sideView!.CreatePreview();
        view.SetParts(_instances, _resolveTexture, selected: -1);
        return view;
    }
    internal Task<ThrowingGameStandTrial> CameraTrialAsync(int? aim, CancellationToken token)
    {
        var snapshot = _instances;
        return _lastTrial is { } trial && aim == LastAim ? Task.FromResult(trial)
            : Task.Run(() => _run(snapshot, aim, token), token);
    }

    private async Task RunAsync(bool aimAtPart)
    {
        if (Busy || !IsInputValid || !IsEnabled) return;
        var selected = Array.IndexOf(_instanceIndices, _placed.SelectedIndex);
        if (aimAtPart && selected < 0) return;
        var snapshot = _instances;
        int? aim = aimAtPart ? selected : null;
        _tool = PlacementTool.None;
        _lastTrial = null;
        RenderIdle();
        _view?.ShowTrail(null, default);
        using var request = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _calculation = request;
        SetStatus(IsSide ? "SideCalculating" : "Calculating");
        RefreshDetails();
        RefreshActions();
        try
        {
            var result = await Task.Run(() => _run(snapshot, aim, request.Token), request.Token);
            if (!ReferenceEquals(_calculation, request) || request.IsCancellationRequested) return;
            _lastTrial = result;
            LastAim = aim;
            StartReplay(result);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or ArithmeticException)
        {
            Trace.TraceWarning("Throwing game integrated stand: {0}.", error.GetType().Name);
            if (ReferenceEquals(_calculation, request)) SetStatus("Failed");
        }
        finally
        {
            if (ReferenceEquals(_calculation, request)) _calculation = null;
            RefreshActions();
        }
    }

    private void Replay()
    {
        if (!Busy && _lastTrial is { } result) StartReplay(result);
    }

    private void StartReplay(ThrowingGameStandTrial result)
    {
        _tool = PlacementTool.None;
        RenderIdle();
        _view?.ShowTrail(result.Flight, _shovel.Center.ToPoint());
        _clock.Restart();
        _timer.Start();
        SetStatus(IsSide ? "SidePlaying" : "Playing");
        RefreshDetails();
        RefreshActions();
        RenderTrial();
    }

    private void Stop()
    {
        CancelPlayback();
        RenderIdle();
        _view?.ShowTrail(null, default);
        SetReadyStatus();
        RefreshDetails();
        RefreshActions();
    }

    private void CancelPlayback()
    {
        _timer.Stop();
        _clock.Reset();
        var request = _calculation;
        _calculation = null;
        request?.Cancel();
    }

    private void RenderIdle()
    {
        if (_sideView is { } side)
        {
            side.Idle();
            return;
        }
        var sequence = _sequence ??= new(_view!, _animation!, _instances);
        sequence.Instances = _instances;
        sequence.Idle();
    }

    private void RenderTrial()
    {
        if (_lastTrial is not { } result) return;
        var elapsed = _clock.Elapsed.TotalSeconds;
        if (_sideView is { } side)
        {
            if (!side.Render(result, elapsed)) return;
        }
        else
        {
            var sequence = _sequence!;
            sequence.Render(result, elapsed, elapsed);
            if (elapsed < sequence.RigDuration || elapsed < sequence.ReleaseTime + ThrowingGameStandSequence.LastAction(result)) return;
        }
        _timer.Stop();
        _clock.Stop();
        ReportTrial(result);
        RefreshDetails();
        RefreshActions();
    }

    private void ReportTrial(ThrowingGameStandTrial result)
    {
        if (result.Hit == ThrowingGameStandHit.Direct) SetStatus("DirectHit", result.Points);
        else if (result.Hit == ThrowingGameStandHit.Chain) SetStatus("ChainHit", result.Points);
        else if (PartName(result.FirstPart) is { } name) SetStatus("PartHit", name);
        else if (result.Flight.Result == ThrowingGameLauncherResult.Obstacle) SetStatus("TerrainHit");
        else SetStatus("Miss");
    }

    private void RefreshDetails()
    {
        _details.Text = "";
        if (_lastTrial is not { } result || (_statusKey is "Ready" or "InvalidPlacements" or "Calculating" or "SideCalculating")) return;
        var flight = result.Flight;
        var force = flight.Speed * _shovel.MassKg / ((1 + flight.Boost / 100)
            * ThrowingGameLauncherSettings.Gravity * ThrowingGameLauncherSettings.PushSeconds);
        var text = IsSide ? Format("SideDetails", flight.Angle, result.CannonPower)
            : Format("Details", flight.Angle, force, _scene!.Run.ReleaseDistance);
        if (!_timer.IsEnabled && result.EmbedChance is { } chance) text += " · " + Format("StickChance", chance * 100);
        if (!_timer.IsEnabled && (result.Hit == ThrowingGameStandHit.Chain || result.FirstPart != result.LastPart)
            && PartName(result.FirstPart) is { } first && PartName(result.LastPart) is { } last)
            text += " · " + Format("ChainDetails", first, last);
        _details.Text = text;
    }

    private string? PartName(int? index) => index is { } i && i >= 0 && i < _instances.Length
        ? _instances[i].Part.Name : null;
}
