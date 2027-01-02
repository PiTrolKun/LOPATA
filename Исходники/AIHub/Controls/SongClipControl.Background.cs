using System.Text.Json;
using System.Windows.Automation;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    // Called only for a new page. Never change the current editor on a queue update.
    internal static SongClipProject? PausedProject(SongClipStore store, BackgroundOperationController controller)
    {
        var selected = controller.State?.Id;
        foreach (var state in controller.PausedOperations
            .Where(s => s.Kind is SongClipAttempt.Kind or H3MusicRunner.Kind or InfiniteTalkRunner.Kind)
            .OrderByDescending(s => s.Id == selected).ThenByDescending(s => s.UpdatedUtc))
        {
            try
            {
                if (!Guid.TryParseExact(state.Project, "N", out _) || state.Input.ValueKind != JsonValueKind.Object
                    || state.Input.Deserialize<SongClipAttempt>() is not { } attempt
                    || attempt.ProjectId != state.Project || !Guid.TryParseExact(attempt.Id, "N", out _)
                    || SongClipAttemptRetirement.RetiredAttempt(state) is not null) continue;
                var project = store.Load(attempt.ProjectId);
                if (!project.Hidden && project.PendingAttemptId == attempt.Id) return project;
            }
            catch (Exception error) when (SongClipStore.LibraryReadError(error) || error is NullReferenceException)
            {
                OwnedProcessRegistry.Log("song_clip_paused_open_failed", "SongClip", detail: error.GetType().Name);
            }
        }
        return null;
    }

    // The scheduler can select another parked job. Resolve this project's immutable
    // attempt rather than treating the tray's last selected operation as its owner.
    private BackgroundOperationState? OwnOperationState
    {
        get
        {
            if (_project.PendingAttemptId.Length == 0 || ApplicationBackgroundOperations.Current is not { } controller)
                return null;
            foreach (var kind in new[] { SongClipAttempt.Kind, H3MusicRunner.Kind, InfiniteTalkRunner.Kind })
            {
                foreach (var state in controller.FindOperations(kind, _project.Id).Concat(controller.StoppedFor(kind, _project.Id)))
                {
                    try
                    {
                        var attempt = state.Input.Deserialize<SongClipAttempt>();
                        if (attempt?.Id == _project.PendingAttemptId && attempt.ProjectId == _project.Id)
                            return state;
                    }
                    catch (JsonException) { }
                }
            }
            return null;
        }
    }

    private bool CanResume(BackgroundOperationState state) =>
        state.Phase == BackgroundOperationPhase.Paused
        || state.Phase == BackgroundOperationPhase.Waiting
            && ApplicationBackgroundOperations.Current?.HasLiveOperation(state.Id) != true;

    private void RefreshGenerationActions()
    {
        RefreshScreenwriter();
        var own = OwnOperationState;
        var resume = own is not null && CanResume(own);
        if (!_busy && own is { Phase: BackgroundOperationPhase.Paused, RequiresDecision: false })
            _status.Text = _stage = _l(own.ManuallyStopped ? "EmergencyStop.Saved" : "SongClip.Paused");
        var edit = !_busy && own is null;
        if (_directionEdit is not null) _directionEdit.IsEnabled = edit && IsNewDirection && _generationAttempt is null;
        _model.IsEnabled = !IsUltra && edit;
        _ultraHelp.IsEnabled = !_busy;
        _ultraRetry.Visibility = IsUltra && !UltraReady && !_busy && SongClipUltraSwitch.Supported(_project.Settings.Deno)
            ? System.Windows.Visibility.Visible : System.Windows.Visibility.Collapsed;
        _size.IsEnabled = edit && (!IsUltra || SongClipUltraSwitch.Supported(_project.Settings.Deno));
        _denoTurbo.IsEnabled = !_busy && own is null;
        if (_denoQuality is not null) _denoQuality.IsEnabled = _denoTurbo.IsEnabled;
        _denoLipSync.IsEnabled = IsDeno && _denoTurbo.IsEnabled;
        _denoAccelerate.IsEnabled = _denoTurbo.IsEnabled && _denoTurbo.IsChecked != true;
        // A parked operation resumes its immutable input, rather than the draft.
        // Keep its visible H3 contract fixed until it is finished or stopped.
        foreach (var choice in new[] { _h3Mode, _motionSize, _motionSteps, _montageClipSeconds, _geekSize, _geekSteps, _geekCardSteps, _geekSeconds, _geekStrength, _infiniteSize, _infiniteSteps, _infiniteAudioCfg, _infiniteVramReserve })
            choice.IsEnabled = !_busy && own is null;
        if (_generate is not null)
        {
            _generate.IsEnabled = SongClipVariantCatalog.CanGenerateModel(_project.Model, _project.Settings.Motion.Mode)
                && _project.Song.Length > 0 && _ultraChecking is null && (resume || edit && (!IsUltra || UltraReady));
            var text = _l(resume ? "SongClip.Resume" : "SongClip.Start");
            if (_generate.Content is System.Windows.Controls.TextBlock label) label.Text = text;
            AutomationProperties.SetName(_generate, text);
        }
        if (_pause is not null)
        {
            _pause.IsEnabled = _ultraChecking is null && !SongClipVariantCatalog.IsRetiredModel(_project.Model, _project.Settings.Motion.Mode) && own is not null && own.Phase != BackgroundOperationPhase.Pausing;
            _pause.Content = resume ? "▶" : "Ⅱ";
            _pause.ToolTip = _l(resume ? "SongClip.Resume" : "SongClip.PauseAction");
            AutomationProperties.SetName(_pause, (string)_pause.ToolTip);
        }
        if (_stop is not null) _stop.IsEnabled = own is not null || _cancel is not null;
        RefreshGenerationInspection(own);
    }

    private async Task PauseResume()
    {
        try
        {
            if(SongClipVariantCatalog.IsRetiredModel(_project.Model, _project.Settings.Motion.Mode)){_status.Text=_l(SongClipVariantCatalog.RetiredMessageKey);return;}
            if ((DirectionVisionState ?? OwnOperationState) is not { } own || ApplicationBackgroundOperations.Current is not { } controller) return;
            if (CanResume(own))
            {
                await controller.RetryPausedRetirementAsync(ApplicationBackgroundOperations.RetireModelsAsync);
                await controller.ResumeAsync(own.Id, ApplicationBackgroundOperations.ExitToken);
            }
            else if (controller.State?.Id == own.Id) await controller.PauseAsync();
        }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
    }
}
