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
    private DockPanel? _screenwriterProjects;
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
        _screenwriterToggle.IsEnabled = !_busy && !_openingScreenwriter && OwnOperationState is null && ScriptOperation is null;
        _screenwriterToggle.IsChecked = _project.ScreenwriterModel is not null;
        _screenwriter?.RefreshOperation();
    }

    private async Task ToggleScreenwriterAsync()
    {
        if (_busy || _openingScreenwriter || !IsDeno) { RefreshScreenwriter(); return; }
        _openingScreenwriter = true;
        try
        {
            if (_screenwriterToggle.IsChecked != true)
            {
                _project.ScreenwriterModel = null;
                Checkpoint();
                return;
            }
            var choice = PickScreenwriterModel();
            if (choice is null || !await EnsureScreenwriterModelAsync(choice, SelectStartAttempt(fresh: true))) return;
            _project.ScreenwriterModel = choice.Id;
            Checkpoint();
        }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
        finally { _openingScreenwriter = false; RefreshScreenwriter(); }
    }

    private SongClipScreenwriterChoice? PickScreenwriterModel()
    {
        var owner = Window.GetWindow(this);
        var window = SongClipScreenwriterUi.Dialog(owner, ScreenwriterText("Title"), 690);
        window.Resources.MergedDictionaries.Add(SongClipScreenwriterUi.ChoiceResources());
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(new TextBlock { Text = ScreenwriterText("Choose"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 14) });
        var caption = new TextBlock { Text = ScreenwriterText("Benchmark"), FontSize = 12, Margin = new(0, 0, 0, 5) };
        caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush"); panel.Children.Add(caption);
        var russian = Language.IetfLanguageTag.StartsWith("ru", StringComparison.OrdinalIgnoreCase);
        var group = Guid.NewGuid().ToString("N");
        var selected = SongClipScreenwriterChoice.All[0];
        foreach (var choice in SongClipScreenwriterChoice.All)
        {
            var item = new StackPanel();
            var title = choice.Name + (choice == SongClipScreenwriterChoice.All[0] ? " · " + ScreenwriterText("Default") : "");
            item.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold });
            item.Children.Add(new TextBlock
            {
                Text = (russian ? choice.TimeRu : choice.TimeEn) + " · " + (russian ? choice.FindingRu : choice.FindingEn),
                TextWrapping = TextWrapping.Wrap
            });
            var option = new RadioButton { Content = item, GroupName = group, IsChecked = choice == selected, Margin = new(0, 6, 0, 6) };
            SongClipScreenwriterUi.ThemeChoice(option);
            AutomationProperties.SetName(option, title);
            option.Checked += (_, _) => selected = choice;
            panel.Children.Add(option);
        }
        var actions = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal, Margin = new(0, 10, 0, 0) };
        var ok = PromptDialogUi.Button(ScreenwriterText("Enable"), () => window.DialogResult = true, primary: true);
        ok.IsDefault = true;
        actions.Children.Add(ok);
        var cancel = PromptDialogUi.Button(ScreenwriterText("Cancel"), () => window.DialogResult = false);
        cancel.IsCancel = true;
        actions.Children.Add(cancel);
        panel.Children.Add(actions);
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        return window.ShowDialog() == true ? selected : null;
    }

    private async Task<bool> EnsureScreenwriterModelAsync(SongClipScreenwriterChoice choice, SongClipAttempt attempt)
    {
        if (string.IsNullOrWhiteSpace(attempt.ModelsRoot)) throw new InvalidDataException("SongClip.PlannerModelMissing");
        if (await choice.IsReadyAsync(attempt, ApplicationBackgroundOperations.ExitToken)) return true;
        if (ApplicationBackgroundOperations.Current is { BlocksNewWork: true } background)
        {
            background.ReportBlocked();
            return false;
        }
        return new SongClipDownloadWindow(Window.GetWindow(this), _l, attempt.ModelsRoot, attempt.Connections,
            attempt.Model, SongClipDeno.Mode, autoDownload: true, requestedCards: choice.Cards(attempt.ModelsRoot)).ShowDialog() == true;
    }

    private async Task StartFromWorkspaceAsync()
    {
        if (!IsDeno || _project.ScreenwriterModel is null || OwnOperationState is not null)
        {
            await StartAsync();
            return;
        }
        if (_busy || _openingScreenwriter || !Checkpoint() || _project.Song.Length == 0) return;
        _openingScreenwriter = true;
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
            if (!ResolveStartReferences()) return;
            var attempt = SelectStartAttempt(fresh: true);
            if (!TryValidateStartAttempt(attempt)) return;
            if (!SongClipAutomaticPreparation.PrepareIfNeeded(attempt, variant =>
                new SongClipDownloadWindow(Window.GetWindow(this), _l, attempt.ModelsRoot, attempt.Connections,
                    variant.Model, variant.Mode, autoDownload: !attempt.ManagedCodecOpsd || SongClipDeno.IsSituational(attempt),
                    requestedCards: attempt.ManagedCodecOpsd ? SongClipAutomaticPreparation.CardsFor(attempt, variant) : null,
                    denoAccelerated: SongClipDeno.Accelerated(attempt)).ShowDialog() == true)) return;
            attempt = await ConfirmStartTimingAsync(attempt, _store.Resolve(attempt.ProjectId, attempt.Song), ApplicationBackgroundOperations.ExitToken);
            _store.Save(_project);
            SongClipScreenwriterUi.Notice(Window.GetWindow(this), ScreenwriterText("Title"), ScreenwriterText("Notice"),
                ScreenwriterText("Continue")).ShowDialog();
            await ShowScreenwriter(attempt, _project.ScreenwriterModel).OpenAsync(token: ApplicationBackgroundOperations.ExitToken);
        }
        catch (Exception error) { _status.Text = FormatEngineFailure(error); }
        finally { _openingScreenwriter = false; RefreshScreenwriter(); }
    }

    internal async Task ResumeScreenwriterAsync(BackgroundOperationState state, CancellationToken token)
    {
        var job = state.Input.Deserialize<SongClipScriptJob>() ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        if (!SongClipModes.IsDeno(job.Attempt)) throw new InvalidDataException("SongClip.InvalidSettings");
        if (_screenwriter is not null && _project.Id != job.Attempt.ProjectId)
            throw new InvalidOperationException("SongClip.OtherOperation");
        if (_screenwriter is null)
        {
            _project = _store.Load(job.Attempt.ProjectId);
            LoadFields();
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
        editor.ModelChanged += id => { _project.ScreenwriterModel = id; _store.Save(_project); };
        _screenwriter = editor;
        SuspendPreview();
        _busy = true;
        _screenwriterViewport!.Visibility = Visibility.Collapsed;
        _screenwriterProjects!.IsEnabled = false;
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
        _screenwriterProjects!.IsEnabled = true;
        RefreshActions();
    }

    private async Task NavigateScreenwriterAsync(bool home)
    {
        try
        {
            if (_screenwriter is { } editor)
            {
                if (editor.Busy || ScriptOperation is not null) return;
                if (editor.HasUncommittedInput && System.Windows.MessageBox.Show(Window.GetWindow(this), ScreenwriterText("Discard"),
                    ScreenwriterText("Title"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
                await editor.ReleaseAsync();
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
