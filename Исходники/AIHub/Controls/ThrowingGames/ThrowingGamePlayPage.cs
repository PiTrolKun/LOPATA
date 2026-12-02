using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Controls.GameSounds;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Orientation = System.Windows.Controls.Orientation;
using Panel = System.Windows.Controls.Panel;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed record ThrowingGamePlayScene(ThrowingGameCameraPlayback Playback, ThrowingGameProjectileSettings Shovel,
    ThrowingGamePlayField Field, Point3D Start, Func<double, Vector3D, Point3D>? SideAim = null);

internal sealed class ThrowingGamePlayPage : UserControl, IDisposable
{
    private const string Prefix = "ThrowingGames.Game.";
    private enum Phase { Preparing, Aiming, Calculating, Flying, Result, Ended }

    private readonly Func<string, string> _localize;
    private readonly ThrowingGamePlayScene _scene;
    private readonly ThrowingGameCameraSettings _camera;
    private readonly ThrowingGamePlay _session;
    private readonly ThrowingGameAimStep[] _steps;
    private readonly ThrowingGameAimOverlay _indicator;
    private readonly GameSoundPlayer _targetSound = new();
    private readonly ThrowingGameEffectPlayback _effects = new();
    private readonly Func<CancellationToken, Task<Dictionary<ThrowingGameEffect, byte[]>>>? _loadEffects;
    private readonly bool _muted;
    private readonly Action<long>? _completed;
    private readonly Button _home;
    private readonly ThrowingGameMusicPlayback _music = new(loop: true);
    private readonly CancellationTokenSource _lifetime = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
    private readonly Stopwatch _clock = new();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
    private readonly TextBlock _score = Text();
    private readonly TextBlock _status = Text(22);
    private readonly TextBlock _hint = Text();
    private readonly TextBlock _warning = Text();
    private readonly Button _continue;
    private readonly Viewport3D _viewport;
    private ThrowingGameAimCursor _cursor = new(Random.Shared);
    private ThrowingGameAim _aim;
    private ThrowingGamePlayReference? _reference;
    private ThrowingGameStandTrial? _trial;
    private ThrowingGameCameraTimeline _timeline;
    private double _resultTime;
    private ThrowingGameCameraPose? _flightPose;
    private ThrowingGameCameraPose? _landingPose;
    private int _stepIndex;
    private Phase _phase;
    private bool _closed;
    private bool _started;
    private byte[]? _targetHitPcm;
    private bool _playedTargetSound;
    private ThrowingGameEffectCues? _effectCues;

    internal ThrowingGamePlayPage(Func<string, string> localize, ThrowingGamePlayScene scene,
        ThrowingGameCameraSettings camera, Action returnToMenu, ThrowingGameMusicPlaylist? music = null,
        Func<CancellationToken, Task<Dictionary<ThrowingGameEffect, byte[]>>>? loadEffects = null,
        bool muted = false, Action<long>? completed = null)
    {
        _localize = localize;
        _scene = scene;
        _camera = camera;
        _muted = muted;
        _loadEffects = muted ? null : loadEffects;
        _completed = completed;
        _session = new(scene.Shovel);
        _steps = scene.SideAim is null ? [ThrowingGameAimStep.Elevation, ThrowingGameAimStep.Direction, ThrowingGameAimStep.Effort]
            : [ThrowingGameAimStep.Elevation, ThrowingGameAimStep.Effort];
        Focusable = true;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        AutomationProperties.SetAutomationId(this, Prefix + "Page");

        var root = new Grid { Background = Brushes.Black, ClipToBounds = true };
        var scenePanel = (Panel)scene.Playback.Viewport;
        scenePanel.Background = Brushes.Black;
        scenePanel.IsHitTestVisible = false;
        _viewport = scene.Playback.ProjectionViewport;
        root.Children.Add(scenePanel);
        _indicator = new ThrowingGameAimOverlay(_viewport);
        root.Children.Add(_indicator);

        var scoreboard = new StackPanel { Children = { _score, _warning } };
        var scorePanel = Card(scoreboard);
        scorePanel.HorizontalAlignment = HorizontalAlignment.Left;
        scorePanel.VerticalAlignment = VerticalAlignment.Top;
        root.Children.Add(scorePanel);
        AutomationProperties.SetAutomationId(_score, Prefix + "Score");
        AutomationProperties.SetAutomationId(_status, Prefix + "Status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_hint, Prefix + "Hint");
        _warning.Foreground = Brushes.Gold;
        _warning.Visibility = Visibility.Collapsed;

        _continue = new Button
        {
            Content = Text(16),
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 8, 0, 0),
            Background = Brushes.DimGray,
            HorizontalAlignment = HorizontalAlignment.Center,
            Visibility = Visibility.Collapsed
        };
        ((TextBlock)_continue.Content).Text = T("Continue");
        AutomationProperties.SetName(_continue, T("Continue"));
        AutomationProperties.SetAutomationId(_continue, Prefix + "Continue");
        _continue.Click += (_, _) => Continue();

        var controls = new StackPanel { Orientation = Orientation.Vertical, Children = { _status, _hint, _continue } };
        var controlsPanel = Card(controls);
        controlsPanel.HorizontalAlignment = HorizontalAlignment.Center;
        controlsPanel.VerticalAlignment = VerticalAlignment.Bottom;
        controlsPanel.Margin = new Thickness(66, 0, 66, 0);
        root.Children.Add(controlsPanel);

        var homeLabel = _localize(ThrowingGameStartMenu.Prefix + "ReturnMenu");
        _home = ThrowingGameStartMenu.CreateButton(Prefix + "ReturnMenu", homeLabel, returnToMenu);
        _home.ToolTip = homeLabel;
        _home.Width = _home.Height = 44;
        _home.Margin = new Thickness(14);
        _home.HorizontalAlignment = HorizontalAlignment.Left;
        _home.VerticalAlignment = VerticalAlignment.Bottom;
        _home.Content = new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M1,10 L11,1 L21,10 L19,10 L19,20 L13,20 L13,14 L9,14 L9,20 L3,20 L3,10 Z"),
            Fill = Brushes.White,
            Width = 22,
            Height = 22,
            Stretch = Stretch.Uniform
        };
        root.Children.Add(_home);
        Content = root;
        RefreshScore();
        _status.Text = T("Preparing");
        _scene.Playback.Idle();
        _scene.Playback.ShowCamera(Pose(ThrowingGameCameraStage.Release));
        _timer.Tick += (_, _) => Tick();
        Loaded += async (_, _) =>
        {
            if (_started || _closed) return;
            _started = true;
            Focus();
            if (music is not null) SetMusic(music);
            await PrepareAsync();
        };
        PreviewKeyDown += OnKeyDown;
    }

    internal void SetMusic(ThrowingGameMusicPlaylist playlist)
    {
        if (!_closed && !_muted) _music.Play(playlist);
    }

    public void Dispose()
    {
        if (_closed) return;
        _closed = true;
        _timer.Stop();
        _lifetime.Cancel();
        _lifetime.Dispose();
        _music.Dispose();
        _effects.Dispose();
        _targetSound.Dispose();
    }

    private async Task PrepareAsync()
    {
        var token = _lifetime.Token;
        try
        {
            var scenePreparation = Task.Run(() =>
                (_scene.Field.Prepare(token), _muted ? null : PrepareTargetSound(token)), token);
            var effectsPreparation = _loadEffects is { } load ? Task.Run(() => load(token), token) : null;
            if (effectsPreparation is not null) await Task.WhenAll(scenePreparation, effectsPreparation);
            var (reference, targetHitPcm) = await scenePreparation;
            if (_closed) return;
            _reference = reference;
            _targetHitPcm = targetHitPcm;
            if (effectsPreparation is not null) _effects.SetClips(await effectsPreparation);
            if (!reference.Hit)
            {
                _warning.Text = T("ReferenceUnavailable");
                _warning.Visibility = Visibility.Visible;
            }
            _clock.Restart();
            _timer.Start();
            Tick();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or ArithmeticException or System.IO.IOException)
        {
            Fail(error);
        }
    }

    private static byte[]? PrepareTargetSound(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try { return ThrowingGameTargetSound.Pcm; }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or InvalidOperationException)
        {
            Trace.TraceWarning("Throwing game target sound preparation: {0}", error);
            return null;
        }
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (_closed || e.Key != Key.Space || _home.IsKeyboardFocusWithin) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (_phase == Phase.Aiming) Advance(Math.Min(_clock.Elapsed.TotalSeconds, ThrowingGamePlay.StageSeconds));
        else if (_phase == Phase.Flying)
        {
            ShowFlight(_resultTime, skipped: true);
            Finish();
        }
        else Continue();
    }

    private void Tick()
    {
        var elapsed = _clock.Elapsed.TotalSeconds;
        switch (_phase)
        {
            case Phase.Preparing:
                if (_scene.Playback.CanCapture && _viewport.ActualWidth > 0) StartAttempt();
                else if (elapsed >= 20) Fail(new InvalidOperationException("The game scene did not become ready."));
                break;
            case Phase.Aiming:
                if (elapsed >= ThrowingGamePlay.StageSeconds) Advance(ThrowingGamePlay.StageSeconds);
                else ShowAim(elapsed);
                break;
            case Phase.Flying:
                ShowFlight(elapsed);
                if (elapsed >= _resultTime) Finish();
                break;
        }
    }

    private void Continue()
    {
        if (_phase == Phase.Result) StartAttempt();
    }

    private void StartAttempt()
    {
        _trial = null;
        _effectCues = null;
        _playedTargetSound = false;
        _aim = default;
        _stepIndex = 0;
        _phase = Phase.Aiming;
        _continue.Visibility = Visibility.Collapsed;
        _scene.Playback.Idle();
        _scene.Playback.ShowCamera(Pose(ThrowingGameCameraStage.Release));
        StartStep();
        _timer.Start();
    }

    private void StartStep()
    {
        _cursor = new(Random.Shared);
        _clock.Restart();
        ShowAim(0);
    }

    private ThrowingGameAim At(ThrowingGameAimStep step, double position) => step switch
    {
        ThrowingGameAimStep.Elevation => _aim with { Elevation = 90 * position },
        ThrowingGameAimStep.Direction => _aim with { Direction = 70 * position - 35 },
        _ => _aim with { Effort = Math.Round(100 * position) }
    };

    private void ShowAim(double elapsed)
    {
        var step = _steps[_stepIndex];
        var position = _cursor.Position(elapsed);
        var aim = At(step, position);
        var heading = aim.Heading(_reference!.Value.Heading);
        var anchor = _scene.SideAim?.Invoke(aim.Elevation, heading) ?? _scene.Start;
        var axis = step == ThrowingGameAimStep.Direction ? heading : ThrowingGameLauncherAnimation.Aim(heading, aim.Elevation);
        _indicator.Show(anchor, axis, step, position);
        var value = step switch
        {
            ThrowingGameAimStep.Elevation => Format("Degrees", aim.Elevation),
            ThrowingGameAimStep.Direction => Format("Bearing", aim.Direction),
            _ => Format("Percent", aim.Effort)
        };
        _status.Text = Format("Step", _stepIndex + 1, _steps.Length, T(step.ToString()), value);
        _hint.Text = Format("AimHint", ThrowingGamePlay.StageSeconds - elapsed);
    }

    private void Advance(double elapsed)
    {
        if (!_muted) _effects.Play(ThrowingGameEffect.AimLock);
        _aim = At(_steps[_stepIndex], _cursor.Position(elapsed));
        if (++_stepIndex < _steps.Length) StartStep();
        else _ = FireAsync();
    }

    private async Task FireAsync()
    {
        _phase = Phase.Calculating;
        _indicator.Hide();
        _status.Text = T("Calculating");
        _hint.Text = string.Empty;
        var aim = _aim;
        var shovel = _session.Shovel;
        var reference = _reference!.Value;
        var token = _lifetime.Token;
        try
        {
            var trial = await Task.Run(() => _scene.Field.Fire(reference, aim, shovel, token), token);
            if (_closed) return;
            _trial = trial;
            (_timeline, _resultTime) = ThrowingGamePlay.ReplayTiming(_scene.Playback.ReleaseTime, trial.Flight.Time,
                ThrowingGameStandSequence.LastAction(trial), _camera.SpeedPercent);
            _flightPose = Pose(ThrowingGameCameraStage.Flight);
            _landingPose = Pose(ThrowingGameCameraStage.Landing);
            if (!_muted)
            {
                var flyby = ThrowingGameEffectPlayback.FlybyTime(trial.Flight, _timeline,
                    Pose(ThrowingGameCameraStage.Release), _flightPose, _landingPose, _scene.Playback.FlightUnits);
                _effectCues = new(trial, _timeline.ReleaseTime, _scene.SideAim is not null, flyby);
            }
            _phase = Phase.Flying;
            _status.Visibility = Visibility.Collapsed;
            _hint.Text = T("SkipHint");
            _clock.Restart();
            ShowFlight(0);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or ArithmeticException or System.IO.IOException)
        {
            Fail(error);
        }
    }

    private void ShowFlight(double elapsed, bool skipped = false)
    {
        var sample = _timeline.SampleTime(elapsed);
        var trial = _trial!;
        _scene.Playback.Render(trial, elapsed, sample);
        _scene.Playback.ShowCamera(_timeline.CameraAt(elapsed, Pose(ThrowingGameCameraStage.Release), _flightPose!, _landingPose!));
        _effectCues?.Advance(sample, _scene.Playback.FootstepCount(elapsed), skipped, _effects.Play);
        if (_targetHitPcm is { } pcm &&
            ThrowingGameTargetSound.TryTakeCue(trial, sample - _timeline.ReleaseTime, ref _playedTargetSound))
        {
            try { _targetSound.PlayPcm(pcm); }
            catch (Exception error) when (error is NAudio.MmException or InvalidOperationException)
            {
                Trace.TraceWarning("Throwing game target sound playback: {0}", error);
            }
        }
    }

    private void Finish()
    {
        var points = _session.Finish(_trial!);
        _phase = _session.Broken ? Phase.Ended : Phase.Result;
        _timer.Stop();
        _status.Text = points > 0 ? Format("Hit", points) : T("Miss");
        _status.Visibility = Visibility.Visible;
        _hint.Text = T(_session.Broken ? "GameOver" : "ContinueHint");
        _continue.Visibility = _session.Broken ? Visibility.Collapsed : Visibility.Visible;
        RefreshScore();
        if (_session.Broken) _completed?.Invoke(_session.Score);
    }

    private void Fail(Exception error)
    {
        if (_closed) return;
        Trace.TraceWarning("Throwing game session: {0}", error);
        _phase = Phase.Ended;
        _timer.Stop();
        _status.Text = T("Failed");
        _status.Visibility = Visibility.Visible;
        _hint.Text = string.Empty;
        _indicator.Hide();
    }

    private void RefreshScore() => _score.Text = Format("Score", _session.Score,
        _session.Shovel.BladeDurability, _session.Shovel.HandleDurability);

    private ThrowingGameCameraPose Pose(ThrowingGameCameraStage stage) =>
        _camera.Pose(stage) ?? _scene.Playback.DefaultPose(stage, _trial);

    private string T(string key) => _localize(Prefix + key);
    private string Format(string key, params object[] values) => string.Format(CultureInfo.CurrentCulture, T(key), values);

    private static TextBlock Text(double size = 15) =>
        new() { Foreground = Brushes.White, FontSize = size, TextWrapping = TextWrapping.Wrap };

    private static Border Card(UIElement content) => new()
    {
        Background = new SolidColorBrush(Color.FromArgb(224, 18, 19, 22)),
        Padding = new Thickness(14, 9, 14, 9),
        Margin = new Thickness(14),
        CornerRadius = new CornerRadius(8),
        Child = content
    };
}
