using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Controls;

internal sealed class MusicResingController : IDisposable
{
    private readonly MusicWorkspaceControl _view;
    private readonly MusicGenerationJobs _jobs;
    private readonly MusicResingStore _store;
    private readonly MusicResingWork _work;
    private readonly MusicResingPublish _publish;
    private readonly BackgroundOperationController? _background;
    private readonly Border _layer = new() { Visibility = Visibility.Collapsed };
    private readonly Border _panel = new() { CornerRadius = new(12), BorderThickness = new(1), Margin = new(3, 3, 3, 84) };
    private readonly CancellationTokenSource _lifetime = new();
    private MusicResingEditor? _editor;
    private MusicResingSource? _source;
    private Func<string, string> _l = key => key;
    private bool _opening, _running, _disposed;

    internal MusicResingController(MusicWorkspaceControl view, Grid workspace, MusicGenerationJobs jobs)
    {
        _view = view;
        _jobs = jobs;
        _store = new(jobs);
        _work = new(jobs);
        _publish = new(jobs);
        _background = ApplicationBackgroundOperations.Current;
        _panel.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        _panel.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        _layer.Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(86, 0, 0, 0));
        _layer.Child = _panel;
        Grid.SetRow(_layer, 1);
        Grid.SetRowSpan(_layer, 3);
        Grid.SetColumnSpan(_layer, workspace.ColumnDefinitions.Count);
        System.Windows.Controls.Panel.SetZIndex(_layer, 20);
        KeyboardNavigation.SetTabNavigation(_layer, KeyboardNavigationMode.Cycle);
        workspace.Children.Add(_layer);
        view.Generation.OpenResing = () => _ = FromSelectionAsync();
        view.Player.TrackChanged += TrackChanged;
        if (_background is not null) _background.Changed += BackgroundChanged;
        Refresh();
    }

    internal void Localize(Func<string, string> localize)
    {
        _l = localize;
        Refresh();
    }

    internal bool Close()
    {
        if (_editor is null) return false;
        _editor.Dispose();
        _editor = null;
        _source = null;
        _panel.Child = null;
        _layer.Visibility = Visibility.Collapsed;
        Refresh();
        if (_view.Generation.ResingButton.IsEnabled) _view.Generation.ResingButton.Focus();
        return true;
    }

    private async Task FromSelectionAsync()
    {
        if (_opening || _disposed || _view.Tracks.SelectedTrack is not { JobId: { } id } track) return;
        try { await OpenAsync(new(id, track.Variant), _view.Player.PlaybackPosition, _lifetime.Token); }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Describe(ex); }
    }

    private async Task OpenAsync(MusicResingSource source, TimeSpan position, CancellationToken token)
    {
        if (_editor is not null && _source == source) return;
        _opening = true;
        try
        {
            var (job, variant) = _work.ReadSource(source);
            var track = MusicGenerationJobs.Track(job, variant, source.Variant);
            if (track.Duration.TotalSeconds < MusicResingSpan.MinimumSeconds)
                throw new InvalidDataException("Music.Resing.RangeInvalid");
            var timing = await new MusicLyricsTimingStore(_jobs).ReadForEditingAsync(job, source.Variant, token);
            token.ThrowIfCancellationRequested();
            Close();
            _view.Player.Pause();
            var audio = File.Exists(variant.AudioFile) ? variant.AudioFile! : variant.ResultPath;
            var latest = _store.Latest(source);
            if (latest?.ResultJobId is { } resultId && File.Exists(Path.Combine(_jobs.Folder(resultId), "job.json"))
                && _jobs.Tracks(resultId).Count > 0) latest = null;
            _source = source;
            _editor = new MusicResingEditor(track, job, audio, timing, position, _l);
            _editor.StartRequested += () => _ = GenerateAsync();
            _editor.PauseRequested += () => _ = PauseAsync();
            _editor.FinishRequested += () => _ = FinishAsync();
            _editor.CloseRequested += () => Close();
            _editor.AlignRequested += () => _ = AlignAsync(source, track);
            _panel.Child = _editor;
            _layer.Visibility = Visibility.Visible;
            ShowDraft(latest, restore: true);
            Refresh();
            _editor.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
        }
        finally { _opening = false; }
    }

    internal async Task ResumeAsync(BackgroundOperationState state, CancellationToken token)
    {
        var input = state.Input.Deserialize<MusicResingOperation>()
            ?? throw new InvalidDataException("Music.Resing.DraftIncomplete");
        var (job, _) = _work.ReadSource(input.Source);
        if (job.ProjectId is { } project && _view.Projects.Current.Id != project)
            _view.Projects.Open(project);
        await OpenAsync(input.Source, TimeSpan.Zero, token);
        var draft = _store.Load(input.Source, input.DraftId);
        ShowDraft(draft, restore: true);
        await RunAsync(draft, input.Candidate, state, token);
    }

    private async Task GenerateAsync()
    {
        if (_disposed || _editor is null || _source is not { } source) return;
        var started = false;
        try
        {
            if (IsPending(source))
            {
                if (_background is not null) await _background.ResumeAsync(_lifetime.Token);
                return;
            }
            if (_running || _background?.BlocksNewWork == true || _background?.HasPending == true)
            {
                _background?.ReportBlocked();
                return;
            }
            var input = _editor.Input();
            var (job, track) = _work.ReadSource(source);
            var flash = MusicFlashCatalog.IsFlash(job.Variation);
            if (flash) MusicFlashResingRange.Validate(input.Span, track.DurationSeconds!.Value);
            var tail = flash && MusicFlashResingRange.IsTail(input.Span);
            _running = started = true;
            Refresh();
            var fast = tail ? false : await MusicStemsPreparationWindow.ChooseAsync(
                _view, _l, _lifetime.Token, _editor.PreferVulkan, offerDownload: true);
            if (fast is null) return;
            var draft = _store.Create(source, input.Span, input.Lyrics, input.Prompt, input.Guidance, input.Count, input.Seed, fast.Value);
            ShowDraft(draft);
            await RunAsync(draft, null, null, _lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Describe(ex); }
        finally { if (started) _running = false; Refresh(); }
    }

    private async Task FinishAsync()
    {
        if (_running || _editor is null || _editor.Candidate < 0 || _source is not { } source) return;
        try
        {
            if (_background?.BlocksNewWork == true || _background?.HasPending == true) { _background.ReportBlocked(); return; }
            var draft = _store.Latest(source) ?? throw new InvalidDataException("Music.Resing.DraftIncomplete");
            await RunAsync(draft, _editor.Candidate, null, _lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Describe(ex); }
    }

    private async Task RunAsync(MusicResingDraft draft, int? candidate, BackgroundOperationState? restored, CancellationToken token)
    {
        var tail = MusicFlashResingRange.IsTail(draft.Span) &&
            MusicFlashCatalog.IsFlash(_jobs.Load(draft.Source.JobId).Variation);
        _running = true;
        Refresh();
        _editor?.Message(_l(candidate is not null ? "Music.Resing.Saving" :
            tail ? "Music.Resing.FlashTailWorking" : "Music.Resing.Working"));
        MusicGenerationJob? result = null;
        try
        {
            var operation = new MusicResingOperation(draft.Source, draft.Id, candidate);
            await ApplicationBackgroundOperations.RunAsync(MusicResingWork.Kind, _l(candidate is not null ? "Music.Resing.Saving" :
                tail ? "Music.Resing.FlashTail" : "Music.Resing.Open"),
                draft.Source.JobId, operation, async attempt =>
                {
                    await ApplicationBackgroundOperations.RetireModelsAsync();
                    if (candidate is { } index)
                    {
                        result = await _publish.FinishAsync(draft, index, _l(tail ? "Music.Resing.FlashTailSuffix" : "Music.Resing.Suffix"),
                            Associate, _view.LyricsPlayback.SynchronizeGeneratedAsync, attempt);
                        return new[] { result.Variants[0].ResultPath };
                    }

                    await Task.Run(() => _work.RunAsync(draft, Status, attempt), attempt);
                    return Array.Empty<string>();
                }, token, restored, notifyOnCompletion: candidate is not null);

            if (result is { } song)
            {
                var timing = await new MusicLyricsTimingStore(_jobs).ReadForEditingAsync(song, 0, token);
                var hasSectionTiming = timing?.Lines.Any(line => line.StartSeconds < draft.Span.End && line.EndSeconds > draft.Span.Start) == true
                    || timing?.Performance?.Entries.Any(line => line.IsConfirmed &&
                        line.StartSeconds < draft.Span.End && line.EndSeconds > draft.Span.Start) == true;
                if (_source == draft.Source) Close();
                _view.Projects.Outcome(song, MusicProjectOutcome.Completed);
                _view.Projects.PresentResing(song);
                Status(_l("Music.Resing.Saved") + " " + song.ResultTitle);
                if (!hasSectionTiming) Status(_l("Music.Resing.CheckKaraoke"));
            }
            else if (_source == draft.Source)
            {
                ShowDraft(_store.Load(draft.Source, draft.Id));
                _editor?.Message(_l("Music.Resing.Ready"));
            }
        }
        finally
        {
            _running = false;
            Refresh();
        }

        Task<MusicGenerationJob> Associate(MusicGenerationJob job) =>
            _view.Dispatcher.InvokeAsync(() => _view.Projects.RecordResing(job, draft.Source.JobId)).Task;
    }

    private async Task PauseAsync()
    {
        try
        {
            if (_source is { } source && IsPending(source) && _background is not null) await _background.PauseAsync();
        }
        catch (Exception ex) { Describe(ex); }
    }

    private async Task AlignAsync(MusicResingSource source, MusicTrack track)
    {
        Close();
        try
        {
            await _view.LyricsPlayback.SynchronizeForResingAsync(track, _lifetime.Token);
            if (!_disposed && _view.Tracks.SelectedTrack is { JobId: { } id } current
                && current.Variant == source.Variant && id == source.JobId)
                await OpenAsync(source, _view.Player.PlaybackPosition, _lifetime.Token);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Describe(ex); }
    }

    private void ShowDraft(MusicResingDraft? draft, bool restore = false) =>
        _editor?.SetDraft(draft, draft is null ? null : index => _store.CandidateAudio(draft, index), restore);

    private bool IsPending(MusicResingSource source) => _background is { HasPending: true, State.Kind: MusicResingWork.Kind }
        && _background.State!.Input.Deserialize<MusicResingOperation>()?.Source == source;

    private void TrackChanged(MusicTrack? track) => Refresh();

    private void BackgroundChanged()
    {
        if (!_disposed && !_view.Dispatcher.HasShutdownStarted) _view.Dispatcher.BeginInvoke(Refresh);
    }

    private void Refresh()
    {
        if (_disposed) return;
        var button = _view.Generation.ResingButton;
        var text = _l("Music.Resing.SelectTrack");
        var available = false;
        if (_view.Player.CurrentTrack is { JobId: { } id } track)
        {
            try
            {
                _work.ReadSource(new(id, track.Variant));
                text = _l("Music.Resing.Open");
                available = true;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException or JsonException or UnauthorizedAccessException)
            { text = _l("Music.Resing.NoRecipe"); }
        }

        button.IsEnabled = available && _editor is null && !_opening;
        button.ToolTip = text;
        System.Windows.Automation.AutomationProperties.SetName(button, _l("Music.Resing.Open"));
        if (_source is { } source && _editor is { } editor)
        {
            var resumable = IsPending(source)
                && _background?.State?.Phase is BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting;
            editor.SetBusy(_running && !resumable, resumable);
        }
    }

    private void Status(string text)
    {
        if (!_disposed && !_view.Dispatcher.HasShutdownStarted)
            _view.Dispatcher.BeginInvoke(() => { if (!_disposed) _view.Status.AppendLog(text); });
    }

    private void Describe(Exception error)
    {
        if (error is OperationCanceledException || _disposed) return;
        var message = error.Message.StartsWith("Music.Resing.", StringComparison.Ordinal) || MusicFlashGpu.IsStatusKey(error.Message)
            ? _l(error.Message) : error.Message;
        _editor?.Message(message);
        Status(message);
    }

    public void Dispose()
    {
        if (_disposed) return;
        Close();
        _disposed = true;
        _lifetime.Cancel();
        _lifetime.Dispose();
        _view.Player.TrackChanged -= TrackChanged;
        _view.Generation.OpenResing = null;
        if (_background is not null) _background.Changed -= BackgroundChanged;
    }

    private sealed record MusicResingOperation(MusicResingSource Source, string DraftId, int? Candidate);
}
