using System.Windows;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services.LivingArcade;
using GameHost = AIHub.Controls.LivingArcade.LivingArcadeGameHost;

namespace AIHub.Controls;

public sealed partial class LivingArcadeControl
{
    private bool _readySuccessor;

    private void StartRun(string id)
    {
        var changedRun = _runId != id;
        _shownOperationId = null;
        _runId = id;
        if (!_ready)
        {
            _pendingStartId = id;
            _status.Text = _l("Arcade.WaitWarmup");
            return;
        }
        try
        {
            var run = _store.Load(id) ?? throw new InvalidOperationException("Arcade.MissingRun");
            if (run.CurrentLevel == 1 && !run.FirstEventsPrepared)
            {
                _pendingStartId = id;
                _status.Text = _l("Arcade.Ai.FirstEvents");
                _ = PrepareFirstEventsAsync(id);
                return;
            }
            if (run.PendingHero is not null && _store.TryAdvanceToReadyLevel(id, out var advanced)) run = advanced!;
            _pendingStartId = null;

            _body.Content = null;
            _host?.Dispose();
            var simulation = CreatePlayableStage(run);
            _simulation = simulation;
            _host = new GameHost();
            _host.ConfigureFeedback(key => _l(key), _language);
            var level = simulation.LevelDefinition;
            _host.SetBackgroundScene(level.Authored && run.CurrentLevel == 1 ? level.Seed : run.Seed, run.CurrentLevel, level.Scenery);
            _host.Audio.EffectsVolume = (float)_effectsVolume;
            _host.Audio.MusicVolume = (float)_musicVolume;
            _host.Audio.AudioFailed += error => OnGenerationStatus("Arcade.AudioUnavailable");
            _host.FrameAdvanced += OnGameFrame;
            _host.PauseRequested += PauseGame;
            _host.RenderingFailed += error => { PauseGame(); ShowError(error); };
            _host.SetSimulation(simulation);
            _host.Audio.StartMusic(level.Seed, level.MusicNotes);
            _playing = true;
            _paused = false;
            _transitioning = false;
            _readySuccessor = false;
            _gameDojoFailed = false;
            ResetGameDojoOrders();
            TrackSavedHero(run.PendingHero ?? run.EntryState);
            _actions.Children.Clear();
            BuildGameChrome(_host.BackgroundColor);
            AnnounceStage(level, simulation.Snapshot);
            _host.Loaded += (_, _) => { if (_playing && !_paused) _host?.Start(); };
            _host.Start();
            _ = LoadEarlierEnemiesAsync(run, simulation);
            if (_generating && changedRun)
            {
                _deferredPreparationRunId = id;
                OnGenerationStatus("Arcade.Busy");
            }
            else _ = PrepareAheadAsync();
        }
        catch (Exception error) { ShowError(error); }
    }

    private LivingArcadeSimulation CreatePlayableStage(LivingArcadeRun run)
    {
        var level = run.Levels[run.CurrentLevel];
        if (run.PendingHero is null)
        {
            var attempt = _store.GetOrCreateAttempt(run.Id);
            level = level with { MiniEvents = attempt.MiniEvents };
        }
        level = LivingArcadePickupSchedule.ForPlay(LivingArcadePacing.ForPlay(level));
        var simulation = new LivingArcadeSimulation(level, run.PendingHero ?? run.EntryState, run.Attempts, run.DeathProgress, run.Penalty);
        simulation.EnableSeamlessLevels([], run.PendingHero is null ? null
            : run.History.LastOrDefault(result => result.Level == run.CurrentLevel)?.Seconds ?? level.DurationSeconds);
        simulation.PenaltyCleared += () => _store.ClearPenaltyIfReached(run.Id, simulation.Snapshot.Progress);
        return simulation;
    }

    private async Task LoadEarlierEnemiesAsync(LivingArcadeRun run, LivingArcadeSimulation simulation)
    {
        try
        {
            var earlier = await Task.Run(() => _store.ReadEarlierReadyLevels(run), _lifetime);
            if (_disposed || _simulation != simulation || _host is not { } host || earlier.Length == 0) return;
            simulation.UseEarlierWaveSources(earlier);
            host.RefreshContinuationSprites();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or System.IO.InvalidDataException)
        { ShowError(error); }
    }

    private void OnGameFrame(LivingArcadeSnapshot snapshot)
    {
        if (_disposed || !_playing || _paused || _transitioning || _simulation is not { } simulation || _runId is not { } id) return;
        if ((DateTime.UtcNow - _lastHud).TotalMilliseconds >= 100)
        {
            _lastHud = DateTime.UtcNow;
            UpdateGameHud(snapshot);
        }
        if (snapshot.IsDefeated)
        {
            _transitioning = true;
            _host?.Stop();
            StopGameDojo();
            _ = FinishDefeatAsync(id, simulation, snapshot);
            return;
        }
        if (simulation.CompletionNeedsCommit)
        {
            var completed = _store.CompleteLevel(id, simulation.ResultHero, snapshot with { IsComplete = true });
            simulation.ConfirmStageCommitted();
            _readySuccessor = completed.Levels.ContainsKey(completed.CurrentLevel + 1);
            _ = PrepareAheadAsync();
        }
        if (simulation.IsInExtension && _readySuccessor)
        {
            if (TryAdvanceSeamlessly(id, simulation)) return;
        }
        SaveExperience(false);
        UpdateGameDojo(snapshot);
    }

    private bool TryAdvanceSeamlessly(string id, LivingArcadeSimulation simulation)
    {
        _readySuccessor = false; // Ready/reward notifications re-arm the check on a gameplay frame.
        if (_host is not { } host) return false;
        _store.RecordExtensionHero(id, simulation.LevelDefinition.Number, simulation.ResultHero);
        if (!_store.TryAdvanceToReadyLevel(id, out var advanced)) return false;
        var run = advanced!;
        var next = CreatePlayableStage(run);
        simulation.CarryCombatTo(next);
        ResetGameDojoOrders();
        _simulation = next;
        host.ContinueWithSimulation(next, run.Seed);
        if (_body.Content is Grid surface)
            surface.Background = new System.Windows.Media.SolidColorBrush(
                (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(host.BackgroundColor));
        TrackSavedHero(run.EntryState);
        AnnounceStage(next.LevelDefinition, next.Snapshot, fanfare: true);
        _ = LoadEarlierEnemiesAsync(run, next);
        _ = PrepareAheadAsync();
        return true;
    }

    private void AnnounceStage(LivingArcadeLevel level, LivingArcadeSnapshot snapshot, bool fanfare = false)
    {
        UpdateGameHud(snapshot);
        var title = _language().StartsWith("en", StringComparison.OrdinalIgnoreCase) ? level.TitleEn : level.TitleRu;
        _status.Text = _l("Arcade.Playing") + " · " + title;
        _host?.ShowStageAnnouncement(string.Format(_l("Arcade.Hud.GameLevel"), level.Number), title, fanfare);
    }

    private void TrackSavedHero(LivingArcadeHeroState hero)
    {
        _lastSavedKills = hero.TotalKills;
        _lastSavedCombatState = CombatStateKey(hero);
        _lastExperienceSave = DateTime.UtcNow;
        _experienceSaveErrorReported = false;
    }

    private async Task FinishDefeatAsync(string id, LivingArcadeSimulation simulation, LivingArcadeSnapshot snapshot)
    {
        try
        {
            if (simulation.IsInExtension)
                _store.RecordExtensionHero(id, simulation.LevelDefinition.Number, simulation.ResultHero, defeated: true);
            else _store.RecordDefeat(id, snapshot.Progress, simulation.ResultHero);
            // Commit the result first; let the final sound finish before releasing its player.
            await Task.Delay(750, _lifetime);
            if (_disposed || _runId != id || _simulation != simulation) return;
            _playing = false;
            _body.Content = null;
            _host?.Dispose();
            _host = null;
            ShowMenuChrome();
            _hud.Visibility = Visibility.Collapsed;
            _gameHud.StageHeader.Visibility = Visibility.Visible;
            var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = System.Windows.HorizontalAlignment.Center, MaxWidth = 850 };
            panel.Children.Add(LiteraryUi.Text(_l("Arcade.Defeat"), true));
            panel.Children.Add(LiteraryUi.Text(_l("Arcade.DefeatHelp")));
            _body.Content = panel;
            _actions.Children.Clear();
            _actions.Children.Add(MakeButton("Arcade.Retry", () => StartRun(id), "Arcade.AttemptContinue", true));
            _actions.Children.Add(MakeButton("Arcade.ToMenu", ShowMenu, "Arcade.ToMenu"));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { ShowError(error); }
    }

    private void PauseGame()
    {
        if (!_playing || _paused) return;
        _paused = true;
        _host?.Stop();
        StopGameDojo();
        SaveExperience();
        _status.Text = _l("Arcade.GamePaused");
        RefreshGamePauseControls();
    }

    private void ResumeGame()
    {
        if (!_playing || !_paused || _transitioning) return;
        _paused = false;
        _status.Text = _l("Arcade.Playing");
        _host?.Start();
        RefreshGamePauseControls();
    }
}
