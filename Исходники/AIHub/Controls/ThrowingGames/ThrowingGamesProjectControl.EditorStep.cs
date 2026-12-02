using System.Diagnostics;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private bool _restoringStep;
    private bool _jumpingStage;
    private Task _stageLoad = Task.CompletedTask;
    private ThrowingGameEditorStep? _lastRememberedStep;

    internal async Task RestoreEditorStepAsync(string? requestedStep = null)
    {
        if (_restoringStep || _stageIndex >= 0 || _savedSource is null || _world!.Settings.Perspective is not { } view) return;
        _restoringStep = true;
        _world.SetBusy(true);
        UpdateRefinementControls();
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            ThrowingGameEditorStep? previous;
            try { previous = _store!.ReadEditorStep(_project!); }
            catch (Exception error) when (IsTerrainReadError(error)) { previous = null; }
            _projectHubUnlocked = previous?.HubUnlocked == true ||
                previous?.Name is nameof(WorldStage.Audio) or nameof(WorldStage.StartScreen) or nameof(WorldStage.Export);
            UpdateStages();
            if (requestedStep is null && previous?.Name == "World") return;
            var name = requestedStep ?? (previous?.View == view ? previous.Name : await _store!.InferEditorStepAsync(_project!, token));
            if (!Enum.TryParse<WorldStage>(name, ignoreCase: false, out var saved) || saved.ToString() != name) return;
            var destination = Array.IndexOf(_stages, saved);
            if (destination < 0) return;
            if ((saved is WorldStage.Audio or WorldStage.StartScreen or WorldStage.Export) && _projectHubUnlocked) ShowStage(destination);
            else await TraverseEditorStepsAsync(0, destination, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game restore step {0}: {1}.", ProjectId, error.GetType().Name);
        }
        finally
        {
            _restoringStep = false;
            _world.SetBusy(false);
            UpdateRefinementControls();
            if (_stageIndex >= 0 || _projectHubUnlocked) RememberEditorStep();
        }
    }

    private async Task NavigateFromProjectHubAsync(int destination)
    {
        if (!_projectHubUnlocked || _restoringStep || IsStageBusy) return;
        ShowHubStatus(null);
        HideProjectOverview();
        if (destination == _stageIndex) return;
        if (destination < 0 || _stages[destination] is WorldStage.Audio or WorldStage.StartScreen or WorldStage.Export)
        {
            ShowStage(destination);
            return;
        }
        if (!_world!.IsReady)
        {
            ShowStage(-1);
            ShowHubStatus("Prerequisite");
            return;
        }

        _restoringStep = _jumpingStage = true;
        _world.SetBusy(true);
        UpdateRefinementControls();
        try
        {
            var start = _stageIndex >= 0 && _stageIndex < destination ? _stageIndex : 0;
            if (!await TraverseEditorStepsAsync(start, destination, ApplicationBackgroundOperations.ExitToken, keepStart: start == _stageIndex))
                ShowHubStatus("Prerequisite");
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game open step {0}: {1}.", ProjectId, error.GetType().Name);
            ShowHubStatus("OpenFailed");
        }
        finally
        {
            _restoringStep = _jumpingStage = false;
            _world.SetBusy(false);
            UpdateRefinementControls();
            RememberEditorStep();
        }
    }

    private async Task<bool> TraverseEditorStepsAsync(int start, int destination, CancellationToken token, bool keepStart = false)
    {
        for (var index = start; index <= destination; index++)
        {
            token.ThrowIfCancellationRequested();
            if (!keepStart || index != start) ShowStage(index);
            if (_stageIndex != index) return false;
            await _stageLoad;
            if (index == destination) return true;
            if (!CanContinueToNextStage
                || _stages[index] == WorldStage.Terrain && _world!.Settings.Perspective == ThrowingGamePerspective.Top && _reviewedTerrain is null
                || _stages[index] == WorldStage.Collision && _calibrationCollision is null) return false;
        }
        return false;
    }

    private void RememberEditorStep()
    {
        if (_restoringStep || _project is null || _world is null) return;
        var step = new ThrowingGameEditorStep(_stageIndex < 0 ? "World" : _stages[_stageIndex].ToString(),
            _world.Settings.Perspective, _projectHubUnlocked);
        if (_lastRememberedStep == step) return;
        try
        {
            _store!.RememberEditorStep(_project, step);
            _lastRememberedStep = step;
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game remember step {0}: {1}.", ProjectId, error.GetType().Name);
        }
    }
}
