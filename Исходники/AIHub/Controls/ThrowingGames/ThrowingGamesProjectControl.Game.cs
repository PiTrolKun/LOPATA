using System.Diagnostics;
using System.Windows;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private Func<ThrowingGamePlayScene>? _createGameScene;

    internal Task<string?> LaunchPackagedGameAsync(ThrowingGameStartWindow menu, bool muted, string player)
    {
        UpdateStages();
        return StartGameAsync(menu, muted, player);
    }

    private void OpenStartScreen()
    {
        if (!_projectHubUnlocked || _restoringStep || IsStageBusy) return;
        if (Window.GetWindow(this) is not { } owner) return;
        if (FindGameWindow(owner) is { } open)
        {
            open.Launch = StartGameAsync;
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }

        _audioWorkspace?.StopPreview();
        try
        {
            var menu = new ThrowingGameStartWindow(_localize, _store!, _project!, StartGameAsync)
            {
                Owner = owner
            };
            menu.Show();
            ShowHubStatus(null);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            Trace.TraceWarning("Throwing game start window {0}: {1}", ProjectId, error);
            ShowHubStatus("GameUnavailable");
        }
    }

    private async Task<string?> StartGameAsync(ThrowingGameStartWindow menu, bool muted, string player)
    {
        if (_restoringStep || IsStageBusy) return ProjectHubPrefix + "GameUnavailable";
        if (_world is not { IsReady: true } || !ThrowingGameExportPlayer.IsPackaged && HasPendingCollisionSceneChanges())
            return ProjectHubPrefix + "GameSaveWorld";
        HideProjectOverview();
        var from = _stageIndex;
        var destination = Array.IndexOf(_stages, WorldStage.IntegratedStand);
        if (destination < 0) return ProjectHubPrefix + "GameUnavailable";
        _restoringStep = true;
        _world.SetBusy(true);
        UpdateRefinementControls();
        ThrowingGamePlayScene? scene = null;
        ThrowingGameCameraSettings? camera = null;
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            if (await TraverseEditorStepsAsync(0, destination, token) && CanContinueToNextStage && _createGameScene is { } createScene)
            {
                scene = createScene();
                camera = ActiveCamera?.Settings ?? ThrowingGameProjects.ReadCamera(_project!, ActiveStand!.IsSide);
            }
        }
        catch (OperationCanceledException) when (ApplicationBackgroundOperations.ExitToken.IsCancellationRequested) { }
        catch (Exception error) when (IsTerrainReadError(error) || error is InvalidOperationException or ArgumentException)
        {
            Trace.TraceWarning("Throwing game open {0}: {1}.", ProjectId, error.GetType().Name);
            scene = null;
        }
        finally
        {
            try
            {
                if (_stageIndex != from)
                {
                    ShowStage(from);
                    await _stageLoad;
                }
            }
            finally
            {
                _restoringStep = false;
                _world.SetBusy(false);
                UpdateRefinementControls();
            }
        }
        if (ApplicationBackgroundOperations.ExitToken.IsCancellationRequested || !menu.IsOpen) return null;
        if (scene is null) return ProjectHubPrefix + "GameUnavailable";

        try
        {
            var project = _project!;
            var side = scene.SideAim is not null;
            var game = new ThrowingGamePlayPage(_localize, scene, camera ?? new(), menu.ReturnToMenu, CurrentMusicPlaylist(),
                token => _store!.PrepareEffectsAsync(project.Id, side, token), muted, score =>
                {
                    try { _store!.RecordGameScore(project.Id, player, score); }
                    catch (Exception error) when (ThrowingGameStartMenu.IsReadError(error))
                    {
                        Trace.TraceWarning("Throwing game record score: {0}", error.GetType().Name);
                        menu.ReportRankingFailure();
                    }
                });
            menu.ShowPlay(game);
            return null;
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException)
        {
            Trace.TraceWarning("Throwing game window {0}: {1}", ProjectId, error);
            return ProjectHubPrefix + "GameUnavailable";
        }
    }

    private ThrowingGameMusicPlaylist CurrentMusicPlaylist(IReadOnlySet<Guid>? excluded = null)
    {
        try { return _store!.MusicPlaylist(_project!.Id, excluded); }
        catch (Exception error) when (ThrowingGameMusicControl.IsMusicError(error))
        {
            Trace.TraceWarning("Throwing game playlist: {0}", error);
            return new(ThrowingGameMusic.Empty.Volume, []);
        }
    }

    private void RefreshGameMusic(IReadOnlySet<Guid>? excluded)
    {
        if (Window.GetWindow(this) is { } owner && FindGameWindow(owner) is { IsPlaying: true } game)
            game.PlayMusic(CurrentMusicPlaylist(excluded));
    }

    private ThrowingGameStartWindow? FindGameWindow(Window owner) => owner.OwnedWindows
        .OfType<ThrowingGameStartWindow>().FirstOrDefault(window => window.ProjectId == ProjectId);
}
