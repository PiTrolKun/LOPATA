using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private readonly CheckBox _screenwriterToggle = new() { Margin = new(8, 2, 4, 2), VerticalAlignment = VerticalAlignment.Center };
    private Button? _newProject;

    private void AllowProjectChanges(bool enabled)
    {
        _newProject!.IsEnabled = _pinProject!.IsEnabled = _name.IsEnabled = enabled;
    }
    private ScrollViewer? _screenwriterViewport;
    private SongClipScreenwriterControl? _screenwriter;
    private bool _openingScreenwriter;

    private string ScreenwriterText(string key) => _l("SongClip.Screenwriter." + key);
    private BackgroundOperationState? ScriptOperation => ApplicationBackgroundOperations.Current?
        .FindOperations(SongClipScreenwriter.Kind, _project.Id).FirstOrDefault();

    private void RefreshScreenwriter()
    {
        _screenwriterToggle.Content = ScreenwriterText("Title");
        AutomationProperties.SetName(_screenwriterToggle, ScreenwriterText("Title"));
        _screenwriterToggle.Visibility = IsDeno && _screenwriter is null ? Visibility.Visible : Visibility.Collapsed;
        var pending = ScriptOperation;
        var free = !_busy && !_openingScreenwriter && OwnOperationState is null;
        _screenwriterToggle.IsEnabled = free && (pending is null || _project.ScreenwriterModel is not null
            && SongClipScreenwriterControl.CanLeaveJob(pending));
        _ultraSlider.IsEnabled = _ultraToggle.IsEnabled = free && pending is null;
        _screenwriterToggle.IsChecked = _project.ScreenwriterModel is not null;
        _screenwriter?.RefreshOperation();
    }

    private void SetOpeningScreenwriter(bool opening)
    {
        _openingScreenwriter = opening;
        // Hold the draft steady while checking the model or reading verified audio timings.
        AllowProjectChanges(!opening && _screenwriter is null);
        _screenwriterViewport!.IsEnabled = !opening;
        RefreshScreenwriter();
    }

    private async Task ToggleScreenwriterAsync()
    {
        if (_busy || _openingScreenwriter || !IsDeno) { RefreshScreenwriter(); return; }
        bool enable = _screenwriterToggle.IsChecked == true;
        SetOpeningScreenwriter(true);
        try
        {
            if (!enable)
            {
                var previous = _project.ScreenwriterModel;
                var pending = ScriptOperation;
                if (pending is not null && !SongClipScreenwriterControl.CanLeaveJob(pending)) return;
                _project.ScreenwriterModel = null;
                try
                {
                    if (!Checkpoint()) { _project.ScreenwriterModel = previous; return; }
                    if (pending is not null) SongClipScreenwriterControl.RemoveWaiting(pending);
                }
                catch { _project.ScreenwriterModel = previous; _store.Save(_project); throw; }
                return;
            }
            var choice = PickScreenwriterModel();
            if (choice is null || !await EnsureScreenwriterModelAsync(choice, SelectStartAttempt(fresh: true))) return;
            _project.ScreenwriterModel = choice.Id;
            Checkpoint();
        }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
        finally { SetOpeningScreenwriter(false); }
    }

    private SongClipScreenwriterChoice? PickScreenwriterModel() => SongClipScreenwriterUi.PickModel(
        Window.GetWindow(this), ScreenwriterText, Language.IetfLanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase),
        ScreenwriterText("Choose"), ScreenwriterText("Enable"), ScreenwriterText("Cancel"));

    private async Task<bool> EnsureScreenwriterModelAsync(SongClipScreenwriterChoice choice, SongClipAttempt attempt)
    {
        if (string.IsNullOrWhiteSpace(attempt.ModelsRoot)) throw new InvalidDataException("SongClip.PlannerModelMissing");
        var token = ApplicationBackgroundOperations.ExitToken;
        SongClipWaveCutPackage? package = null;
        if (choice.Id == SongClipWaveCut.Id)
        {
            var previous = _status.Text;
            var checking = _l("SongClip.WaveCutChecking");
            _status.Text = checking;
            try { package = await SongClipWaveCutPackage.ResolveAsync(attempt.ModelsRoot, token); }
            finally { if (_status.Text == checking) _status.Text = previous; }
            if (package.MissingBytes == 0) return true;
        }
        else if (await choice.IsReadyAsync(attempt, token)) return true;
        if (ApplicationBackgroundOperations.Current is { BlocksNewWork: true } background)
        {
            background.ReportBlocked();
            return false;
        }
        return new SongClipDownloadWindow(Window.GetWindow(this), _l, attempt.ModelsRoot, attempt.Connections,
            attempt.Model, SongClipDeno.Mode, autoDownload: true, requestedCards: package?.Cards ?? choice.Cards(attempt.ModelsRoot),
            missingBytes: package?.MissingBytes).ShowDialog() == true;
    }

    private async Task StartFromWorkspaceAsync()
    {
        if (IsUltra && OwnOperationState is null && !UltraReady) return;
        if (!IsDeno || _project.ScreenwriterModel is null || OwnOperationState is not null)
        {
            await StartAsync();
            return;
        }
        if (_busy || _openingScreenwriter || !Checkpoint() || _project.Song.Length == 0) return;
        SetOpeningScreenwriter(true);
        try
        {
            if (ScriptOperation is { } pending && ApplicationBackgroundOperations.Current is { } controller)
            {
                await controller.ResumeAsync(pending.Id, ApplicationBackgroundOperations.ExitToken);
                return;
            }
            if (ApplicationBackgroundOperations.Current is { BlocksNewWork: true } background)
            {
                background.ReportBlocked();
                return;
            }
            if (!await ResolveStartReferencesAsync()) return;
            var attempt = SelectStartAttempt(fresh: true);
            if (!TryValidateStartAttempt(attempt)) return;
            if (!PrepareClipComponents(attempt)) return;
            attempt = await ConfirmStartTimingAsync(attempt, _store.Resolve(attempt.ProjectId, attempt.Song), ApplicationBackgroundOperations.ExitToken);
            if (attempt.ProjectId != _project.Id || attempt.NewDirection != IsNewDirection || _project.ScreenwriterModel is null)
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            _project.NewDirection = attempt.NewDirection;
            _store.Save(_project);
            SongClipScreenwriterUi.Notice(Window.GetWindow(this), ScreenwriterText("Title"), ScreenwriterText("Notice"),
                ScreenwriterText("Continue")).ShowDialog();
            await ShowScreenwriter(attempt, _project.ScreenwriterModel).OpenAsync(token: ApplicationBackgroundOperations.ExitToken);
        }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
        finally { SetOpeningScreenwriter(false); }
    }

    internal async Task ResumeScreenwriterAsync(BackgroundOperationState state, CancellationToken token)
    {
        if (_ultraChecking is { } check) await check.Task.WaitAsync(token);
        var job = state.Input.Deserialize<SongClipScriptJob>() ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        if (!SongClipModes.IsDeno(job.Attempt)) throw new InvalidDataException("SongClip.InvalidSettings");
        if (_screenwriter is not null && _project.Id != job.Attempt.ProjectId)
            throw new InvalidOperationException("SongClip.OtherOperation");
        if (_screenwriter is null)
        {
            _project = _store.Load(job.Attempt.ProjectId);
            LoadFields();
        }
        if (!job.Attempt.NewDirection)
        {
            if (ApplicationBackgroundOperations.Current is { } controller &&
                SongClipAttemptRetirement.LegacyPreparation(state) && !controller.HasLiveOperation(state.Id))
                controller.DiscardPending(state.Id);
            _status.Text = _l("SongClip.Direction.NewScript");
            RefreshActions();
            return;
        }
        await ShowScreenwriter(job.Attempt, job.Model).OpenAsync(state, token);
    }

    private SongClipScreenwriterControl ShowScreenwriter(SongClipAttempt attempt, string model)
    {
        if (_screenwriter is not null) return _screenwriter;
        var editor = new SongClipScreenwriterControl(new(attempt, _store), SongClipScreenwriterChoice.For(model).Id, _l,
            choice => EnsureScreenwriterModelAsync(choice, attempt), async approved =>
            {
                CloseScreenwriter();
                await StartAsync(approved);
            }, russianInterface: () => Language.IetfLanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase));
        editor.ModelChanged += id =>
        {
            var previous = _project.ScreenwriterModel;
            _project.ScreenwriterModel = id;
            try { _store.Save(_project); }
            catch { _project.ScreenwriterModel = previous; throw; }
        };
        _screenwriter = editor;
        ReleaseWorkspacePreview();
        _busy = true;
        _screenwriterViewport!.Visibility = Visibility.Collapsed;
        _strip.Visibility = Visibility.Collapsed;
        AllowProjectChanges(false);
        Grid.SetRow(editor, 1); ((Grid)Content).Children.Add(editor);
        RefreshActions();
        return editor;
    }

    private void CloseScreenwriter()
    {
        if (_screenwriter is not { } editor) return;
        ((Grid)Content).Children.Remove(editor);
        _screenwriter = null;
        _busy = false;
        _screenwriterViewport!.Visibility = Visibility.Visible;
        UpdateStrip();
        AllowProjectChanges(true);
        RefreshActions();
    }

    private async Task NavigateScreenwriterAsync(bool home)
    {
        if (_openingScreenwriter && _screenwriter is null) return;
        try
        {
            if (_screenwriter is { } editor)
            {
                if (!await editor.PrepareToLeaveAsync() || editor != _screenwriter) return;
                await editor.ReleaseAsync();
                if (editor != _screenwriter || editor.Busy) return;
                CloseScreenwriter();
                if (!home) return;
            }
            if ((!_busy || home) && Checkpoint())
            {
                if (home) HomeRequested?.Invoke();
                else BackRequested?.Invoke();
            }
        }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
    }

    private async Task RetireHiddenScreenwriterAsync()
    {
        try { if (_screenwriter is { Busy: false } editor) await editor.ReleaseAsync(); }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
    }
}
