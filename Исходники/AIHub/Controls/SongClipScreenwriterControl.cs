using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using UserControl = System.Windows.Controls.UserControl;
using Point = System.Windows.Point;
using Orientation = System.Windows.Controls.Orientation;
using ShapePath = System.Windows.Shapes.Path;
using Color = System.Windows.Media.Color;

namespace AIHub.Controls;

internal enum SongClipScriptPurpose { Generate, TranslateView, TranslateEditor, TranslateManualEdit, ImportMarkdown, TranslateChineseView }

internal sealed record SongClipScriptJob(SongClipAttempt Attempt, string Version, string Model, int Scene = 0, string Wishes = "",
    SongClipScriptPurpose Purpose = SongClipScriptPurpose.Generate, bool Reasoning = false, bool RussianView = false,
    string? RequestId = null, SongClipMarkdownImport? Import = null);

internal sealed partial class SongClipScreenwriterControl : UserControl
{
    private sealed record SceneRow(FrameworkElement Panel, TextBox Editor, Button Save, Button Discard, Button Regenerate,
        Button Back, Button Forward, CheckBox? Turbo, SceneTimingRow Timing, SceneReferenceRow References, ScoreRow? Score);
    private sealed record SceneDraft(string Text, bool Russian);
    private readonly SongClipScreenwriter _script;
    private readonly SongClipScreenwriterModel _model = new();
    private readonly Func<string, string> _l;
    private readonly Func<SongClipScreenwriterChoice, Task<bool>> _ensureComponents;
    private readonly Func<SongClipAttempt, Task> _submit;
    private readonly TextBox _userLog = LogBox(), _modelLog = LogBox();
    private readonly TextBlock _active = new() { FontSize = 23, FontWeight = FontWeights.Bold,
        Foreground = new SolidColorBrush(Color.FromRgb(212, 65, 65)), TextWrapping = TextWrapping.NoWrap },
        _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _scenes = new();
    private readonly TreeView _tree = new();
    private readonly ScrollViewer _scroll;
    private readonly FrameworkElement _loading;
    private readonly Button _back, _forward, _regenerate, _submitButton, _pause;
    private readonly Dictionary<string, RadioButton> _choices = [];
    private readonly Dictionary<int, SceneRow> _rows = [];
    private readonly Dictionary<(string Version, int Scene), SceneDraft> _drafts = [];
    private int _workingStart, _workingCount;
    private string? _shownVersion, _buildingVersion;
    private bool _refreshing, _busy, _whole;
    private string _selectedModel;

    internal SongClipScreenwriterControl(SongClipScreenwriter script, string model, Func<string, string> localize,
        Func<SongClipScreenwriterChoice, Task<bool>> ensureComponents, Func<SongClipAttempt, Task> submit, Func<bool>? russianInterface = null)
    {
        _script = script; _selectedModel = model; _l = localize; _ensureComponents = ensureComponents; _submit = submit;
        _useRussianInterface = russianInterface ?? (() => false);
        Resources.MergedDictionaries.Add(SongClipScreenwriterUi.ChoiceResources());
        var root = new Grid { Margin = new(3) };
        Content = root;
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });

        var top = new Grid { Margin = new(0, 0, 0, 6) };
        foreach (var column in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto })
            top.ColumnDefinitions.Add(new() { Width = column });
        root.Children.Add(top);
        AutomationProperties.SetAutomationId(_userLog, "SongClip.Screenwriter.UserLog");
        AutomationProperties.SetAutomationId(_modelLog, "SongClip.Screenwriter.ModelLog");
        AutomationProperties.SetAutomationId(_active, "SongClip.Screenwriter.ActiveModel");
        Place(top, Section(T("UserLog"), _userLog, alignTop: true), 0);
        var commands = new StackPanel { Margin = new(6, 0, 6, 0) };
        var activeModelHeading = new Viewbox
        {
            Child = _active, StretchDirection = StretchDirection.DownOnly,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left, MaxWidth = 340
        };
        top.SizeChanged += (_, e) => activeModelHeading.MaxWidth = Math.Max(340, e.NewSize.Width * .4);
        commands.Children.Add(activeModelHeading);
        _regenerate = ButtonFor("Regenerate", () => ExecuteAsync(FullJob()));
        commands.Children.Add(_regenerate);
        _back = ButtonFor("Back", () => SelectVersion(-1));
        _forward = ButtonFor("Forward", () => SelectVersion(1));
        var editorCommands = BuildEditorCommands();
        AddTimingUndo(editorCommands);
        commands.Children.Add(editorCommands);
        Place(top, commands, 1);
        Place(top, Section(T("ModelLog"), _modelLog, alignTop: true), 2);

        var choices = new StackPanel { Margin = new(8, 0, 0, 0), MaxWidth = 250 };
        var benchmark = new TextBlock { Text = T("Benchmark"), FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new(5) };
        benchmark.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        choices.Children.Add(benchmark);
        var group = Guid.NewGuid().ToString("N");
        var russian = RussianInterface;
        foreach (var option in SongClipScreenwriterChoice.All)
        {
            var radio = new RadioButton
            {
                GroupName = group, Margin = new(5),
                Content = new TextBlock { Text = option.Name + " · " + (russian ? option.TimeRu : option.TimeEn), TextWrapping = TextWrapping.Wrap },
                ToolTip = russian ? option.FindingRu : option.FindingEn
            };
            SongClipScreenwriterUi.ThemeChoice(radio);
            AutomationProperties.SetAutomationId(radio, "SongClip.Screenwriter.Model." + option.Id);
            choices.Children.Add(radio);
            _choices.Add(option.Id, radio);
            radio.Checked += async (_, _) => { if (!_refreshing) await ChangeModelAsync(option); };
        }
        Place(top, choices, 3);

        var body = new Grid();
        body.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new() { Width = new(182) });
        Grid.SetRow(body, 1); root.Children.Add(body);
        _scroll = new() { Content = _scenes, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CanContentScroll = false };
        AutomationProperties.SetAutomationId(_scroll, "SongClip.Screenwriter.Scenes");
        Place(body, _scroll, 0);
        _loading = Spinner();
        Place(body, _loading, 0);
        _tree.SelectedItemChanged += (_, e) =>
        {
            if (e.NewValue is not TreeViewItem { Tag: int index } || !_rows.TryGetValue(index, out var item)) return;
            _scenes.UpdateLayout();
            var topOffset = item.Panel.TranslatePoint(new Point(), _scenes).Y;
            _scroll.ScrollToVerticalOffset(topOffset - Math.Max(0, _scroll.ViewportHeight - item.Panel.ActualHeight) / 2);
        };
        AutomationProperties.SetAutomationId(_tree, "SongClip.Screenwriter.Tree");
        SongClipScreenwriterUi.ThemeTree(_tree);
        Place(body, Section(T("Tree"), _tree), 1);

        _submitButton = ButtonFor("Start", ApproveAsync);
        _pause = ButtonFor("Pause", PauseAsync);
        _finish = ButtonFor("Finish", FinishAsync);
        _openReport = ButtonFor("OpenReport", OpenReport);
        _openReport.Visibility = Visibility.Collapsed;
        var footer = new DockPanel { Margin = new(0, 6, 0, 0) };
        DockPanel.SetDock(_submitButton, Dock.Right); footer.Children.Add(_submitButton);
        DockPanel.SetDock(_pause, Dock.Right); footer.Children.Add(_pause);
        var notices = new StackPanel();
        notices.Children.Add(_status);
        var links = new WrapPanel();
        links.Children.Add(_finish);
        links.Children.Add(_openReport);
        notices.Children.Add(links);
        footer.Children.Add(notices);
        Grid.SetRow(footer, 2); root.Children.Add(footer);
        _model.Reasoning = text => Dispatcher.BeginInvoke(() => Append(_modelLog, text, line: false), DispatcherPriority.Background);
        InitializeSceneTiming();
        Refresh();
    }

    private string T(string key) => _l("SongClip.Screenwriter." + key);
    internal bool Busy => _busy;
    internal bool HasUncommittedInput => _drafts.Count > 0 || StoryChanged;
    private bool HasUnsaved => HasUncommittedInput
        || _script.State?.Selected?.Scenes.Any(scene => scene.PendingRussian is not null) == true;
    internal Task ReleaseAsync() => _model.DisposeAsync().AsTask();

    private BackgroundOperationState? Operation => ApplicationBackgroundOperations.Current?
        .FindOperations(SongClipScreenwriter.Kind, _script.Attempt.ProjectId).FirstOrDefault();

    internal async Task OpenAsync(BackgroundOperationState? restored = null, CancellationToken token = default)
    {
        if (restored is not null)
        {
            var job = restored.Input.Deserialize<SongClipScriptJob>() ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            if (job.Purpose == SongClipScriptPurpose.Generate) _think = job.Reasoning;
            await ExecuteAsync(job, restored, token);
            return;
        }
        SetBusy(true);
        try
        {
            await _script.TryLoadAsync(token);
            if (await _script.RestoreStoryReviewAsync(token))
            {
                _status.Text = DirectionText("Pending");
                return;
            }
        }
        catch (Exception error) { ShowError(error); return; }
        finally { SetBusy(false); }
        if (_script.State?.Selected is { Complete: true })
        {
            await ChangeModelAsync(SongClipScreenwriterChoice.For(_selectedModel), initial: true);
            return;
        }
        await ExecuteAsync(FullJob());
    }

    private SongClipScriptJob FullJob()
    {
        var current = _script.State?.Selected;
        var id = current is { Complete: false } && current.Model == _selectedModel && current.Reasoning == _think
            ? current.Id : Guid.NewGuid().ToString("N");
        return new(_script.Attempt, id, _selectedModel, Reasoning: _think, RussianView: _showRussian);
    }

    private async Task ExecuteAsync(SongClipScriptJob job, BackgroundOperationState? restored = null, CancellationToken token = default)
    {
        if (_busy || restored is null && Operation is not null) return;
        _whole = job.Purpose == SongClipScriptPurpose.Generate && job.Scene == 0;
        _buildingVersion = job.Version;
        _settled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (job.Purpose == SongClipScriptPurpose.TranslateView)
            _viewTranslation = new(TaskCreationOptions.RunContinuationsAsynchronously);
        SetBusy(true);
        _status.Text = "";
        _openReport.Visibility = Visibility.Collapsed;
        _reportPath = null;
        var operation = job.Purpose switch
        {
            SongClipScriptPurpose.ImportMarkdown => T("MarkdownImport"),
            SongClipScriptPurpose.Generate => _whole ? T("Preparing") : $"{T("RegenerateScene")} {job.Scene}",
            _ => T("Translating")
        };
        Append(_userLog, operation);
        SceneTranslationFailure? translationFailure = null;
        try
        {
            var choice = SongClipScreenwriterChoice.For(job.Model);
            if (restored is null && !await _ensureComponents(choice)) return;
            var completed = await ApplicationBackgroundOperations.RunAsync(SongClipScreenwriter.Kind,
                operation, job.Attempt.ProjectId, job,
                async ct =>
                {
                    if (!OperatingOnUi()) throw new InvalidOperationException();
                    SongClipRecovery.Current?.Listen(Report);
                    VideoFailureReport.StartWriter(id => _script.Journal(id, job.Version, job.Model, job.Reasoning));
                    var journal = VideoFailureReport.Writer;
                    journal?.Begin(restored is not null, _whole, job.Scene,
                        _script.State?.Versions.FirstOrDefault(v => v.Id == job.Version)?.Scenes.Count ?? 0);
                    journal?.Record(SongClipWriterJournal.Action.Prepare);
                    if (!RussianInterface && job.Purpose == SongClipScriptPurpose.TranslateEditor)
                        return false;
                    if (_whole && job.Attempt.NewDirection)
                    {
                        if (!await _script.PrepareDirectionAsync(_model, job.Model, RussianInterface, Report, ct))
                            return true;
                    }
                    else await _script.PrepareAsync(Report, ct);
                    var state = _script.State!;
                    var version = state.Versions.SingleOrDefault(version => version.Id == job.Version);
                    if (version is null)
                    {
                        if (!_whole) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
                        version = new() { Id = job.Version, Model = job.Model, Reasoning = job.Reasoning };
                        state.Versions.Add(version);
                        state.Selection = state.Versions.Count - 1;
                        _script.Save();
                    }
                    if (_whole && (version.Model != job.Model || version.Reasoning != job.Reasoning))
                        throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
                    if (!RussianInterface && job.Purpose == SongClipScriptPurpose.TranslateManualEdit &&
                        (job.Scene < 1 || job.Scene > version.Scenes.Count || !ChineseDraft(version.Scenes[job.Scene - 1])))
                        return false;
                    Append(_modelLog, T("Warming") + " " + choice.Name);
                    journal?.Record(SongClipWriterJournal.Action.Warm, saved: version.Scenes.Count);
                    await _model.WarmAsync(job.Attempt, job.Model, ct);
                    ReportCpuFallback();
                    if (!_whole) journal?.Record(job.Purpose switch
                    {
                        SongClipScriptPurpose.ImportMarkdown => SongClipWriterJournal.Action.Import,
                        SongClipScriptPurpose.Generate => SongClipWriterJournal.Action.Regenerate,
                        _ => SongClipWriterJournal.Action.Translate
                    }, job.Scene);
                    if (job.Purpose == SongClipScriptPurpose.ImportMarkdown)
                    {
                        try { await RunMarkdownImportAsync(state, version, job, ct); }
                        catch (SongClipMarkdownException error) { throw new BackgroundOperationFailedException(error.Message, error); }
                    }
                    else if (job.Purpose != SongClipScriptPurpose.Generate)
                        await RunTranslationAsync(version, job, ct);
                    else if (_whole)
                    {
                        var shown = SongClipScreenwriter.VisibleCount(version.Scenes.Count, state.Analysis.Slots.Length);
                        await _script.GenerateAsync(version, _model, Report, plan =>
                        {
                            ct.ThrowIfCancellationRequested();
                            version.AcceptPrefix(plan);
                            _script.Save();
                            var visible = SongClipScreenwriter.VisibleCount(version.Scenes.Count, state.Analysis.Slots.Length);
                            if (visible > shown)
                            {
                                shown = visible;
                                Append(_modelLog, $"{T("Accepted")} {shown}/{state.Analysis.Slots.Length}");
                            }
                            Range(0, 0);
                        }, Range, ct);
                        version.Complete = true;
                        _script.Save();
                        if (RussianInterface && job.RussianView)
                            await TranslateVersionAsync(version, ct);
                    }
                    else
                    {
                        Range(job.Scene, 1);
                        var scene = version.Scenes[job.Scene - 1];
                        if (job.RequestId is null || scene.Current.RequestId != job.RequestId)
                        {
                            var revision = await _script.EditAsync(_script.CurrentPlan(version), job.Scene, job.Wishes, _model, ct,
                                job.Reasoning);
                            ct.ThrowIfCancellationRequested();
                            AddRevision(version, job.Scene, revision with { RequestId = job.RequestId });
                        }
                        if (RussianInterface) await TranslateSceneAsync(version, job.Scene, ct);
                    }
                    journal?.Record(SongClipWriterJournal.Action.Completed, saved: version.Scenes.Count);
                    return true;
                }, token, restored, releaseModels: ReleaseAsync, notifyOnCompletion: _whole);
            if (completed && job.Purpose != SongClipScriptPurpose.ImportMarkdown)
                _status.Text = _script.PendingStory is not null ? DirectionText("Pending")
                    : _whole ? T("Complete") : job.Purpose == SongClipScriptPurpose.Generate ? T("SceneReady")
                    : T("TranslationReady");
        }
        catch (OperationCanceledException)
        {
            var stopped = Operation;
            _status.Text = stopped is null ? _l("SongClip.Canceled") : T("StoppedDraft");
            if (stopped?.Private != true && restored?.Private != true && _script.State?.Selected is { } current)
                _script.History(current)?.Record(stopped?.Phase == BackgroundOperationPhase.Paused
                    ? SongClipWriterJournal.Action.Pause : SongClipWriterJournal.Action.Stop, saved: current.Scenes.Count);
            Append(_userLog, _status.Text);
        }
        catch (BackgroundOperationFailedException error) when (error.InnerException is SceneTranslationFailure failure)
        {
            translationFailure = failure;
            _translationOffers++;
            ShowError(failure.InnerException ?? error);
            ShowReport(error);
        }
        catch (BackgroundOperationFailedException error) when (error.InnerException is SongClipMarkdownException invalid)
        { ShowError(invalid); ShowReport(error); }
        catch (Exception error) when (_whole && error.Data[nameof(SongClipReferenceIssue)] is SongClipReferenceIssue issue
            && _script.State?.Versions.FirstOrDefault(v => v.Id == job.Version) is { Complete: false } partial
            && issue.Scene > partial.Scenes.Count)
        {
            _status.Text = RejectedScene(issue, partial.Scenes.Count, T);
            Append(_modelLog, _status.Text);
            Append(_userLog, _status.Text);
            ShowReport(error);
        }
        catch (Exception error) { ShowError(error); ShowReport(error); }
        finally
        {
            var viewTranslation = _viewTranslation;
            _viewTranslation = null;
            _workingStart = _workingCount = 0;
            _buildingVersion = null;
            SetBusy(false);
            _settled?.TrySetResult();
            viewTranslation?.TrySetResult();
            ScheduleTranslation();
        }
        if (translationFailure is { } rejected)
            _ = Dispatcher.InvokeAsync(async () =>
            {
                try { await OfferTranslationModelAsync(job, rejected); }
                finally { _translationOffers--; ScheduleTranslation(); }
            }, DispatcherPriority.ContextIdle);
    }

    private bool OperatingOnUi() => Dispatcher.CheckAccess();

    private async Task ChangeModelAsync(SongClipScreenwriterChoice choice, bool initial = false)
    {
        if (_busy || !initial && _selectedModel == choice.Id) return;
        var pending = Operation;
        if (pending is not null && !CanLeaveJob(pending)) { Refresh(); return; }
        if (!initial && _script.State?.Selected is { Complete: false, Scenes.Count: > 0 } partial
            && partial.Model != choice.Id && System.Windows.MessageBox.Show(Window.GetWindow(this),
                T("SwitchVersion"), T("Title"), MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK)
        { Refresh(); return; }
        var previous = _selectedModel;
        SetBusy(true);
        try
        {
            using var audit = ComponentAudit.CaptureOperation();
            if (pending is not null && ApplicationBackgroundOperations.Current is { } background)
                await background.ParkScreenwriterAsync(_script.Attempt.ProjectId, pending.Id, ReleaseAsync);
            if (choice.Id == SongClipWaveCut.Id) Append(_modelLog, _l("SongClip.WaveCutChecking"));
            if (!await _ensureComponents(choice)) return;
            var warmToken = ApplicationBackgroundOperations.ExitToken;
            using var lease = ApplicationBackgroundOperations.Current?.BeginAuxiliary(ref warmToken, _l("SongClip.OtherOperation"));
            Append(_modelLog, T("Warming") + " " + choice.Name);
            await _model.WarmAsync(_script.Attempt, choice.Id, warmToken);
            warmToken.ThrowIfCancellationRequested();
            ReportCpuFallback();
            ModelChanged?.Invoke(choice.Id);
            try { if (pending is not null) RemoveWaiting(pending); }
            catch { ModelChanged?.Invoke(previous); throw; }
            _selectedModel = choice.Id;
            if (_script.State?.Selected is { } version && !initial && pending?.Private != true)
                _script.Journal(Guid.Empty, version.Id, choice.Id, _think).Record(SongClipWriterJournal.Action.ChangeModel, saved: version.Scenes.Count);
            if (pending is not null) _status.Text = T("StoppedDraft");
            Append(_userLog, T("Active") + " " + choice.Name);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            _selectedModel = previous;
            ShowError(error);
        }
        catch (OperationCanceledException) { _selectedModel = previous; }
        finally { SetBusy(false); }
    }

    internal event Action<string>? ModelChanged;

    private void ReportCpuFallback()
    {
        if (_model.CpuFallback is { } reason) Report(0, "SongClip.Screenwriter.Cpu" + reason);
    }

    private void Report(double _, string message)
    {
        if (!Dispatcher.CheckAccess()) { Dispatcher.BeginInvoke(() => Report(0, message)); return; }
        if (SongClipRecovery.Display(message, _l) is { } retry)
        {
            Append(_userLog, retry);
            Append(_modelLog, retry);
            return;
        }
        if (message.StartsWith('{'))
        {
            try
            {
                using var json = JsonDocument.Parse(message);
                var data = json.RootElement;
                if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("stage", out var stage)
                    && stage.ValueKind == JsonValueKind.String && stage.GetString() is { } stageKey
                    && data.TryGetProperty("current", out var from) && data.TryGetProperty("total", out var total))
                {
                    if (stageKey == "SongClip.PlanningBatch")
                    {
                        var id = data.TryGetProperty("model", out var planner) && planner.ValueKind == JsonValueKind.String
                            ? planner.GetString() : _selectedModel;
                        var name = SongClipScreenwriterChoice.All.FirstOrDefault(choice => choice.Id == id)?.Name ?? id;
                        message = string.Format(_l(stageKey), from, total, name);
                    }
                    else message = $"{_l(stageKey)} · {from}/{total}";
                }
            }
            catch (JsonException) { }
        }
        Append(_modelLog, message.StartsWith("SongClip.", StringComparison.Ordinal) ? _l(message) : message);
    }

    private void Range(int start, int count)
    {
        _workingStart = start; _workingCount = count;
        Refresh();
    }

    internal void RefreshOperation()
    {
        Refresh();
        ScheduleTranslation();
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == LanguageProperty && _languageButton is not null) Refresh();
    }

    private async Task PauseAsync()
    {
        try
        {
            if (Operation is not { } job || ApplicationBackgroundOperations.Current is not { } controller) return;
            if (job.Phase is BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting)
                await controller.ResumeAsync(job.Id, ApplicationBackgroundOperations.ExitToken);
            else await controller.PauseAsync(job.Id);
        }
        catch (Exception error) { ShowError(error); }
        finally { Refresh(); }
    }

    private void SelectVersion(int step)
    {
        if (_script.State is not { } state || HasUnsaved || _busy && !_whole) return;
        var index = state.Selection + step;
        if (index < 0 || index >= state.Versions.Count) return;
        state.Selection = index;
        _script.Save();
        Append(_userLog, $"{T("Version")} {index + 1}");
        Refresh();
    }

    private async Task ApproveAsync()
    {
        if (_busy || HasUnsaved || _script.State?.Selected is not { Complete: true } version) return;
        SetBusy(true);
        try
        {
            var approved = _script.Approve(version);
            Append(_userLog, T("Start"));
            if (_scenePlayback.Range is not null) _scenePlayback.Stop();
            await ReleaseAsync();
            await _submit(approved);
        }
        catch (Exception error) { ShowError(error); }
        finally { SetBusy(false); }
    }

    private bool Locked(SongClipScriptVersion version, int index) => _busy && version.Id == _buildingVersion
        && index >= _workingStart && index < _workingStart + _workingCount;

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Refresh();
    }

    private void Refresh() => Refresh(preserveScenePlayback: false);

    private void Refresh(bool preserveScenePlayback)
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var state = _script.State;
            var version = state?.Selected;
            var job = Operation;
            var idle = !_busy && job is null;
            var history = state is not null && !HasUnsaved && (!_busy || _whole);
            _active.Text = T("Active") + " " + SongClipScreenwriterChoice.For(_selectedModel).Name;
            RefreshLanguageControls(version, idle);
            RefreshMarkdownControls(version, idle);
            RefreshTimingUndo(version, idle);
            _back.IsEnabled = history && state!.Selection > 0;
            _forward.IsEnabled = history && state!.Selection + 1 < state.Versions.Count;
            var resume = version is { Complete: false, Scenes.Count: > 0 } && version.Model == _selectedModel
                && version.Reasoning == _think && version.Scenes.Count < state!.Analysis.Slots.Length;
            var caption = resume ? string.Format(T("ResumeFrom"), version!.Scenes.Count + 1) : T("Regenerate");
            _regenerate.Content = _regenerate.ToolTip = caption;
            AutomationProperties.SetName(_regenerate, caption);
            _regenerate.IsEnabled = idle && !HasUnsaved;
            var englishReady = version?.Scenes.All(scene => SongClipScreenwriterTranslation.IsEnglish(scene.Current.Text)) == true;
            _submitButton.IsEnabled = idle && !HasUnsaved && version?.Complete == true && englishReady;
            _submitButton.ToolTip = version?.Complete == true && !englishReady ? T("EnglishRequired") : T("Start");
            ToolTipService.SetShowOnDisabled(_submitButton, true);
            _pause.Visibility = job is null ? Visibility.Collapsed : Visibility.Visible;
            _pause.IsEnabled = job is { Phase: BackgroundOperationPhase.Running } || !_busy && job is not null && CanLeaveJob(job);
            _pause.Content = job?.Phase is BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting ? T("Resume") : T("Pause");
            var stopped = !_busy && job is not null && CanLeaveJob(job);
            _finish.Visibility = stopped ? Visibility.Visible : Visibility.Collapsed;
            foreach (var (id, radio) in _choices) { radio.IsEnabled = (idle || stopped) && !HasUncommittedInput; radio.IsChecked = id == _selectedModel; }
            if (_shownVersion != version?.Id)
            {
                if (!preserveScenePlayback && _scenePlayback.Range is not null) _scenePlayback.Stop();
                _shownVersion = version?.Id;
                _scenes.Children.Clear(); _tree.Items.Clear(); _rows.Clear();
                _scroll.ScrollToTop();
            }
            var visible = version is null ? 0 : _busy && _whole && version.Id == _buildingVersion && !version.Complete
                ? SongClipScreenwriter.VisibleCount(version.Scenes.Count, state!.Analysis.Slots.Length)
                : version.Scenes.Count;
            _loading.Visibility = _busy && visible == 0 ? Visibility.Visible : Visibility.Collapsed;
            RefreshStoryReview(idle);
            var slots = version is null ? [] : version.Slots(state!.Analysis);
            var referencesReady = version is not null && ReferencesReady(version);
            for (var index = 1; index <= visible; index++)
            {
                var scene = version!.Scenes[index - 1];
                if (!_rows.TryGetValue(index, out var row))
                {
                    row = BuildScene(version, index);
                    _rows.Add(index, row); _scenes.Children.Add(row.Panel);
                    _tree.Items.Add(new TreeViewItem { Header = $"{T("Scene")} {index}", Tag = index });
                }
                var pending = _drafts.TryGetValue((version.Id, index), out var draft) || scene.PendingRussian is not null;
                var russianText = ShowsRussian(version, index);
                var foreignDraft = draft is not null && draft.Russian != RussianInterface;
                var foreignPending = !RussianInterface && scene.PendingRussian is not null && !ChineseDraft(scene);
                var value = (foreignDraft ? null : draft?.Text)
                    ?? (foreignPending ? null : scene.PendingRussian)
                    ?? (russianText ? scene.Current.RussianText : null) ?? OriginalOrEnglish(scene.Current);
                if (row.Editor.Text != value) row.Editor.Text = value;
                var locked = Locked(version, index);
                var shot = version.CurrentShot(index);
                RefreshReferenceRow(row.References, shot, referencesReady);
                row.References.Repair.Visibility = SongClipSubjectSyntax.Broken(shot.Prompt)
                    ? Visibility.Visible : Visibility.Collapsed;
                row.References.Repair.IsEnabled = referencesReady && !pending;
                if (row.Score is { } score) RefreshScore(score, version, shot, row.Editor, row.References);
                if (row.Turbo is { } turbo)
                {
                    var decision = SongClipSceneTurbo.Choose(shot with
                    {
                        Prompt = pending && !foreignDraft ? value : scene.Current.Text
                    }, scene.TurboOverride);
                    turbo.IsChecked = decision.Turbo;
                    turbo.IsEnabled = !locked;
                    var reason = _l("SongClip.DenoSceneReason." + decision.Reason);
                    turbo.ToolTip = reason;
                    AutomationProperties.SetHelpText(turbo, reason);
                }
                row.Editor.IsReadOnly = locked || foreignDraft || foreignPending
                    || RussianInterface && (!russianText || scene.Current.RussianText is null && scene.PendingRussian is null);
                row.Editor.ToolTip = foreignDraft || foreignPending
                    ? T("EditLanguageChanged") : row.Editor.IsReadOnly && RussianInterface && !locked ? T("EditRussian") : null;
                var legacyRussian = russianText && scene.Current.RussianText is not null
                    && !SongClipScreenwriterTranslation.IsEnglish(scene.Current.Text);
                row.Save.Visibility = (pending || legacyRussian) && !foreignDraft && !foreignPending
                    ? Visibility.Visible : Visibility.Collapsed;
                row.Save.IsEnabled = !locked;
                row.Discard.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
                row.Discard.IsEnabled = !locked;
                row.Back.IsEnabled = (idle || stopped) && !pending && scene.Position > 0;
                row.Forward.IsEnabled = (idle || stopped) && !pending && scene.Position + 1 < scene.Revisions.Count;
                row.Regenerate.IsEnabled = idle && !pending;
                RefreshTimingRow(row.Timing, version, slots[index - 1], state!.Analysis.DurationSeconds, idle);
            }
        }
        finally { _refreshing = false; }
    }

    private SceneRow BuildScene(SongClipScriptVersion version, int index)
    {
        var editor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 75,
            MaxHeight = 235, MaxLength = 6000, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetAutomationId(editor, $"SongClip.Screenwriter.Scene.{index}");
        editor.PreviewMouseLeftButtonDown += (_, _) => BeginSceneEdit(version, index);
        editor.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.F2 || !RussianInterface) return;
            e.Handled = true;
            BeginSceneEdit(version, index);
        };
        editor.TextChanged += (_, _) =>
        {
            if (_refreshing || editor.IsReadOnly) return;
            var scene = version.Scenes[index - 1];
            var saved = scene.PendingRussian ?? (RussianInterface ? scene.Current.RussianText : OriginalOrEnglish(scene.Current));
            if (editor.Text == saved) _drafts.Remove((version.Id, index));
            else _drafts[(version.Id, index)] = new(editor.Text, RussianInterface);
            Refresh();
        };
        var undo = ButtonFor("Back", () => MoveScene(version, index, -1), "‹");
        var redo = ButtonFor("Forward", () => MoveScene(version, index, 1), "›");
        var save = ButtonFor("SaveScene", () => SaveEdit(version, index), "✓");
        var discard = ButtonFor("DiscardEdit", () => DiscardEdit(version, index), "×");
        var regen = ButtonFor("RegenerateScene", async () =>
        {
            if (_busy || _drafts.ContainsKey((version.Id, index)) || version.Scenes[index - 1].PendingRussian is not null) return;
            if (Wishes(index) is { } wishes)
                await ExecuteAsync(new(_script.Attempt, version.Id, _selectedModel, index, wishes,
                    Reasoning: _think, RequestId: Guid.NewGuid().ToString("N")));
        });
        var heading = new Grid { Margin = new(0, 0, 0, 4) };
        heading.ColumnDefinitions.Add(new());
        heading.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        heading.ColumnDefinitions.Add(new());
        var actions = new WrapPanel
        {
            HorizontalAlignment = System.Windows.HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top
        };
        foreach (var action in new[] { undo, redo, save, discard, regen })
            actions.Children.Add(action);
        CheckBox? turbo = null;
        if (SongClipDeno.IsSituational(_script.Attempt))
        {
            turbo = new CheckBox { Content = _l("SongClip.SceneTurbo"), VerticalAlignment = VerticalAlignment.Center, Margin = new(4, 0, 8, 0) };
            turbo.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimaryBrush");
            AutomationProperties.SetAutomationId(turbo, $"SongClip.Screenwriter.SceneTurbo.{index}");
            turbo.Checked += SaveTurbo;
            turbo.Unchecked += SaveTurbo;
            actions.Children.Insert(0, turbo);

            void SaveTurbo(object sender, RoutedEventArgs e)
            {
                if (_refreshing || Locked(version, index)) return;
                version.Scenes[index - 1].TurboOverride = ((CheckBox)sender).IsChecked == true;
                _script.Save();
                Refresh();
            }
        }
        var timing = BuildTimingRow(version, index);
        Place(heading, timing.Heading, 0);
        Place(heading, timing.Merge, 1);
        Place(heading, actions, 2);
        var panel = new StackPanel { Margin = new(0, 0, 8, 8) };
        var references = BuildReferenceRow(version, index);
        var score = _script.Attempt.NewDirection ? new ScoreRow(editor) : null;
        panel.Children.Add(heading); panel.Children.Add(references.Panel);
        if (score is not null) panel.Children.Add(score.Marks);
        panel.Children.Add(timing.Lyrics); panel.Children.Add(editor);
        return new(panel, editor, save, discard, regen, undo, redo, turbo, timing, references, score);
    }

    private void SaveEdit(SongClipScriptVersion version, int index)
    {
        if (Locked(version, index)) return;
        var scene = version.Scenes[index - 1];
        var key = (version.Id, index);
        var draft = _drafts.GetValueOrDefault(key);
        if (draft is not null && draft.Russian != RussianInterface ||
            !RussianInterface && scene.PendingRussian is not null && !ChineseDraft(scene)) return;
        var text = draft?.Text ?? scene.PendingRussian;
        if (text is null && RussianInterface && !SongClipScreenwriterTranslation.IsEnglish(scene.Current.Text))
            text = scene.Current.RussianText;
        if (text is null) return;
        try
        {
            var plan = version.BasePlan!;
            var formatted = text.Trim();
            SongClipMontageProtocol.ValidateEditedShot(version.CurrentShot(index) with { Prompt = formatted }, plan.ReferenceRoles);
            if (RussianInterface || SongClipScreenwriterTranslation.HasHan(formatted)) QueueManualTranslation(version, index, formatted);
            else
            {
                SongClipScreenwriterTranslation.RequireEnglish(formatted);
                AddRevision(version, index, new(formatted, null));
                _drafts.Remove(key);
                Append(_userLog, $"{T("SaveScene")} {index}");
            }
            _status.Text = "";
        }
        catch (Exception error) { ShowError(error); }
        Refresh();
    }

    private void AddRevision(SongClipScriptVersion version, int index, SongClipSceneRevision revision) =>
        _script.SaveRevisions(version, [(index, revision)]);

    private void MoveScene(SongClipScriptVersion version, int index, int delta)
    {
        if (_busy || _drafts.ContainsKey((version.Id, index))) return;
        try
        {
            if (_script.MoveSceneRevision(version, index, delta) is { } next)
                Append(_userLog, $"{T("Scene")} {index} · {T("Version")} {next + 1}");
        }
        catch (Exception error) { ShowError(error); }
        Refresh();
    }

    private string? Wishes(int index)
    {
        var owner = Window.GetWindow(this);
        var window = SongClipScreenwriterUi.Dialog(owner, $"{T("RegenerateScene")} {index}", 460);
        var panel = new StackPanel { Margin = new(18) };
        panel.Children.Add(new TextBlock { Text = T("Wishes") });
        var input = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 96, MaxLength = 4000, Margin = new(0, 6, 0, 10) };
        panel.Children.Add(input);
        var confirm = PromptDialogUi.Button(T("RegenerateScene"), () => window.DialogResult = true, primary: true);
        confirm.IsDefault = true;
        var cancel = PromptDialogUi.Button(T("Cancel"), () => window.DialogResult = false);
        cancel.IsCancel = true;
        panel.Children.Add(Row(confirm, cancel));
        window.Content = panel;
        input.Focus();
        return window.ShowDialog() == true ? input.Text.Trim() : null;
    }

    private FrameworkElement Spinner()
    {
        var grid = new Grid { Width = 90, Height = 90, HorizontalAlignment = System.Windows.HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        var arc = new ShapePath { Data = Geometry.Parse("M 45,5 A 40,40 0 1 1 5,45"), StrokeThickness = 7,
            StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, RenderTransformOrigin = new(.5, .5) };
        arc.SetResourceReference(Shape.StrokeProperty, "AccentBrush");
        var rotation = new RotateTransform(); arc.RenderTransform = rotation;
        grid.Children.Add(arc);
        grid.IsVisibleChanged += (_, _) =>
        {
            rotation.BeginAnimation(RotateTransform.AngleProperty, grid.IsVisible
                ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever } : null);
        };
        AutomationProperties.SetName(grid, T("Preparing"));
        return grid;
    }

    private static TextBox LogBox() => new()
    {
        IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Height = 105, VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private static StackPanel Row(params UIElement[] elements)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var item in elements) row.Children.Add(item);
        return row;
    }

    private static DockPanel Section(string title, UIElement element, bool alignTop = false)
    {
        var panel = new DockPanel { Margin = new(3) };
        if (alignTop) panel.VerticalAlignment = VerticalAlignment.Top;
        var heading = new TextBlock { Text = title, Margin = new(0, 0, 0, 4), FontWeight = FontWeights.SemiBold };
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading); panel.Children.Add(element);
        return panel;
    }

    private Button ButtonFor(string key, Action action, string? content = null) =>
        ButtonFor(key, () => { action(); return Task.CompletedTask; }, content);

    private Button ButtonFor(string key, Func<Task> action, string? content = null)
    {
        var button = new Button { Content = content ?? T(key), ToolTip = T(key), Padding = new(8, 5, 8, 5), Margin = new(2) };
        AutomationProperties.SetAutomationId(button, "SongClip.Screenwriter." + key);
        AutomationProperties.SetName(button, T(key));
        button.Click += async (_, _) =>
        {
            try { await action(); }
            catch (Exception error) { ShowError(error); }
        };
        return button;
    }

    private static void Place(Grid grid, UIElement item, int column) { Grid.SetColumn(item, column); grid.Children.Add(item); }

    private static void Append(TextBox log, string text, bool line = true)
    {
        if (log.Text.Length > 24000) log.Text = log.Text[^16000..];
        log.AppendText(line && log.Text.Length != 0 ? $"\n{text}" : text);
        log.ScrollToEnd();
    }

    private void ShowError(Exception error)
    {
        _status.Text = DescribeError(error);
        Append(_userLog, _status.Text);
        Append(_modelLog, _status.Text);
        if (error.Data[nameof(SongClipReferenceIssue)] is SongClipReferenceIssue issue
            && issue.Scene > 0 && issue.Scene <= _tree.Items.Count && _tree.Items[issue.Scene - 1] is TreeViewItem row)
            row.IsSelected = true;
    }

    private string DescribeError(Exception error)
    {
        if (error.Data[nameof(SongClipReferenceIssue)] is SongClipReferenceIssue issue)
            return string.Format(T(issue.Key), issue.Scene, issue.Pictures, issue.Marker);
        var message = error.Message.StartsWith("SongClip.", StringComparison.Ordinal)
            || error.Message.StartsWith("VideoPrep.", StringComparison.Ordinal) ? _l(error.Message) : error.Message;
        return error is SongClipMarkdownException { Scene: { } scene } ? string.Format(message, scene) : message;
    }
}
