using System.IO;
using System.Windows;
using System.Windows.Automation;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private CancellationTokenSource? _visionCancel;
    private bool _visionProgress;
    private BackgroundOperationState? DirectionVisionState => _generationAttempt is null && OwnOperationState is null
        ? ApplicationBackgroundOperations.Current?.FindOperations(SongClipReferenceVisionJob.Kind, _project.Id).FirstOrDefault()
        : null;

    private void RefreshDirectionVision()
    {
        if (DirectionVisionState is not { } state)
        {
            if (_visionProgress) _progress.IsIndeterminate = _visionProgress = false;
            return;
        }
        var resume = CanResume(state);
        if (_pause is not null)
        {
            _pause.IsEnabled = resume || state.Phase == BackgroundOperationPhase.Running;
            _pause.Content = resume ? "▶" : "Ⅱ";
            _pause.ToolTip = _l(resume ? "SongClip.Resume" : "SongClip.PauseAction");
            AutomationProperties.SetName(_pause, (string)_pause.ToolTip);
        }
        if (_stop is not null) _stop.IsEnabled = true;
        if (_generate is not null) _generate.IsEnabled = false;
        _visionProgress = true;
        _progress.IsIndeterminate = state.Phase is BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing;
        _status.Text = state.Phase switch
        {
            BackgroundOperationPhase.Pausing => _l("Tray.Pausing"),
            BackgroundOperationPhase.Paused => DirRefText("VisionPaused"),
            BackgroundOperationPhase.Waiting when state.RequiresDecision => _l("Tray.NeedsInput"),
            BackgroundOperationPhase.Waiting when state.UserPaused => DirRefText("VisionPaused"),
            _ => DirRefText("Analyzing")
        };
    }

    private bool StopDirectionVision()
    {
        if (_visionCancel is not null) { _visionCancel.Cancel(); return true; }
        if (DirectionVisionState is not { } state || ApplicationBackgroundOperations.Current is not { } controller)
            return false;
        if (!controller.HasLiveOperation(state.Id))
        {
            controller.DiscardPending(state.Id);
            _status.Text = DirRefText("SavedWithoutAnalysis");
            RefreshActions();
        }
        return true;
    }

    private bool CanReviewDirectionVision(Window owner) => IsVisible && owner.IsVisible
        && owner.WindowState != WindowState.Minimized && !ApplicationBackgroundOperations.ExitToken.IsCancellationRequested;

    private async Task WaitForDirectionWindowAsync(Window owner, CancellationToken token)
    {
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Check() { if (CanReviewDirectionVision(owner)) ready.TrySetResult(); }
        void VisibilityChanged(object? sender, DependencyPropertyChangedEventArgs e) => Check();
        void StateChanged(object? sender, EventArgs e) => Check();
        IsVisibleChanged += VisibilityChanged;
        owner.IsVisibleChanged += VisibilityChanged;
        owner.StateChanged += StateChanged;
        try { Check(); await ready.Task.WaitAsync(token); }
        finally
        {
            IsVisibleChanged -= VisibilityChanged;
            owner.IsVisibleChanged -= VisibilityChanged;
            owner.StateChanged -= StateChanged;
        }
    }

    private async Task<SongClipReference?> RunDirectionVisionAsync(BackgroundOperationState state,
        ManagedModelLibraryStore library, CancellationToken token)
    {
        var job = SongClipReferenceVisionJob.Read(state);
        using var cancel = _visionCancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            var result = await SongClipReferenceVisionJob.RunAsync(state, _store, library, completed =>
            {
                if (_project.Id != job.ProjectId || !IsNewDirection || !SongClipReferences.For(_project).Contains(job.Reference))
                    throw new InvalidDataException(SongClipReferenceVisionJob.Changed);
                SaveDirectionReference(completed);
            }, cancel.Token);
            _status.Text = DirRefText("VisionDone");
            return result;
        }
        catch (OperationCanceledException)
        {
            _status.Text = DirRefText("SavedWithoutAnalysis");
            return null;
        }
        catch (Exception error)
        {
            AppendDirectionWarning(ReferenceWarning(error, _l, FormatEngineProgress));
            return null;
        }
        finally { _visionCancel = null; RefreshActions(); }
    }

    internal static string ReferenceWarning(Exception error, Func<string, string> localize, Func<string, string> format)
    {
        var cause = error is BackgroundOperationFailedException { InnerException: { } inner } ? inner : error;
        string Text(string suffix) => localize("SongClip.DirRef." + suffix);
        const double gib = 1024d * 1024 * 1024;
        var reason = cause switch
        {
            LetItOutMemoryException { RequiredBytes: long required, AvailableBytes: long available } =>
                string.Format(Text("MemoryRequired"), required / gib, available / gib),
            { Message: "LetItOut.RamRequired" } => Text("MemoryUnavailable"),
            { Message: "LetItOut.VramChanged" } => Text("VideoMemoryChanged"),
            { Message: "LetItOut.Preparation.EngineRequired" } => Text("EngineRequired"),
            LetItOutChatContextException => Text("DescriptionTooLong"),
            LetItOutChatIncompleteException => localize("ImageLayers.InvalidReply"),
            _ when cause.Message.StartsWith("ImageLayers.", StringComparison.Ordinal) => localize(cause.Message),
            _ => format(cause.Message)
        };
        return reason + " " + Text("SavedWithoutAnalysis");
    }

    internal async Task ResumeDirectionVisionAsync(BackgroundOperationState state, CancellationToken token)
    {
        var job = SongClipReferenceVisionJob.Read(state);
        if (_ultraChecking is { } check) await check.Task.WaitAsync(token);
        if (_busy || _openingScreenwriter || _screenwriter is not null || !Checkpoint())
            throw new InvalidOperationException("SongClip.OtherOperation");
        var previousId = _project.Id;
        _project = _store.Load(job.ProjectId);
        _referenceIndex = Math.Max(0, Array.FindIndex(SongClipReferences.For(_project), r => r.File == job.Reference.File));
        LoadFields();
        _busy = true; SetInputs(false); RefreshActions();
        try { await RunDirectionVisionAsync(state, new ManagedModelLibraryStore(), token); }
        finally
        {
            _busy = false;
            SetInputs(true);
            LoadFields();
            RecheckUltraAfterVision(previousId);
        }
    }

    private void RecheckUltraAfterVision(string previousId)
    {
        if (previousId != _project.Id || IsUltra && !UltraReady) QueueUltraCheck();
    }

    private void AcknowledgeDirectionVision(string projectId, SongClipReference reference)
    {
        var controller = ApplicationBackgroundOperations.Current;
        if (controller?.State is not { } state) return;
        foreach (var notice in state.Notices.Where(item => item.Kind == SongClipReferenceVisionJob.Kind && item.Project == projectId))
        {
            try
            {
                if (controller.LoadResult(notice.Id) is { } completed && completed.Project == projectId &&
                    SongClipReferenceVisionJob.Result(completed).Direction!.Reading == reference.Direction!.Reading)
                    controller.Acknowledge(notice.Id);
            }
            catch (Exception error)
            {
                OwnedProcessRegistry.Log("reference_notice_failed", SongClipReferenceVisionJob.Kind, detail: error.GetType().Name);
            }
        }
    }

    internal async Task ShowDirectionVisionResultAsync(BackgroundOperationState state)
    {
        var result = SongClipReferenceVisionJob.Result(state);
        if (!_busy && !_openingScreenwriter && _screenwriter is null && Checkpoint())
        {
            try
            {
                var project = _store.Load(state.Project!);
                var index = Array.FindIndex(SongClipReferences.For(project), r => r.File == result.File &&
                    r.Direction?.Reading == result.Direction!.Reading);
                if (index >= 0 && SongClipDirectionReference.IsCurrent(result, _store.Resolve(project.Id, result.File)))
                {
                    var previousId = _project.Id;
                    _project = project; _referenceIndex = index; LoadFields();
                    try { await EditDirectionReferenceAsync(); }
                    finally { RecheckUltraAfterVision(previousId); }
                    return;
                }
            }
            catch (Exception e) when (e is IOException or InvalidDataException) { }
        }
        // A superseded observation remains viewable without restoring obsolete user input.
        var reading = result.Direction!.Reading!;
        var current = state.Project == _project.Id && SongClipReferences.For(_project).Any(r => r.Direction?.Reading == reading);
        System.Windows.MessageBox.Show(Window.GetWindow(this), string.Join("\n\n",
            DirRefText(current ? "AI" : "VisionArchive"), result.Description, reading.Visible, reading.Details, reading.Possible, reading.Unknown),
            DirRefText("VisionJob"));
        ApplicationBackgroundOperations.Current?.Acknowledge(state.Id);
    }
}
