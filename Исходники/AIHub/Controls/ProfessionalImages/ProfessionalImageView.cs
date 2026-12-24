using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView : UserControl
{
    private readonly ProfessionalImageStore _store;
    private readonly Func<string, string> _localize;
    private readonly Func<string?> _metadataAuthor;
    private readonly Func<VisualComponents> _components;
    private readonly TextBlock _projectName = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _status = new();
    private readonly TextBlock _hint = new();
    private readonly TextBox _prompt = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 66 };
    private readonly TextBox _width = new() { Text = "1024", MinWidth = 66 };
    private readonly TextBox _height = new() { Text = "1024", MinWidth = 66 };
    private readonly CheckBox _changes = new();
    private readonly ComboBox _model = new() { DisplayMemberPath = nameof(Choice.Name), MinWidth = 155 };
    private readonly ListBox _pins = new();
    private readonly Button _import, _export, _toolAction, _clear, _pin, _unpin, _appearance;
    private readonly Button _saveObject, _openLibrary;
    private readonly Button _history, _viewAccepted, _acceptFull, _acceptPart, _preview, _undo, _branch, _pause, _resume, _stop;
    private FrameworkElement _projectControls = null!;
    private ProfessionalImageProject? _project;
    private ProfessionalImageCandidate? _candidate;
    private ProfessionalImageVersion? _viewVersion;
    private ProfessionalImageRegion? _region;
    private CancellationTokenSource? _attempt;
    private string? _jobId;
    private bool _refreshing;

    private sealed record Choice(string Id, string Name)
    {
        public override string ToString() => Name;
    }

    internal static ProfessionalImageStore CreateStore() =>
        new(Path.Combine(AppDataPaths.BaseDirectory, "ProfessionalImages"));

    internal ProfessionalImageView(Func<string, string>? localize = null, Func<string?>? metadataAuthor = null,
        Func<VisualComponents>? components = null, ProfessionalImageStore? store = null,
        ProfessionalImageObjectLibrary? library = null, bool sceneRefinement = false)
    {
        _sceneRefinement = sceneRefinement;
        if (localize is null)
        {
            var language = new LocalizationService();
            language.Load("ru");
            localize = language.T;
        }
        _localize = localize;
        _metadataAuthor = metadataAuthor ?? (() => null);
        _components = components ?? (() => new(new StorageSettingsStore().LoadOrCreate(), 1));
        _store = store ?? CreateStore();
        _library = library ?? new(Path.Combine(AppDataPaths.BaseDirectory, "ProfessionalImageObjects"));
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        _import = ButtonFor("Import", _sceneRefinement ? ImportLayer : OpenImportMenu);
        if (!_sceneRefinement) ConfigureImportMenu();
        _export = ButtonFor("Export", () => RunUiAsync(ExportAsync));
        _toolAction = ButtonFor("ToolAction", ApplyCanvasTool);
        ContextMenuService.SetShowOnDisabled(_toolAction, true);
        _clear = ButtonFor("ClearRegion", () => { ClearSelection(); DrawRegions(); UpdateCommands(); });
        _pin = ButtonFor("Pin", AddPin);
        _unpin = ButtonFor("Unpin", RemovePin);
        _appearance = ButtonFor("KeepAppearance", SaveAppearance);
        _saveObject = ButtonFor("SaveObject", SaveObject);
        _saveObject.ToolTip = T("SaveLibraryHint");
        AutomationProperties.SetHelpText(_saveObject, T("SaveLibraryHint"));
        _openLibrary = ButtonFor("ObjectLibrary", OpenObjectLibrary);
        _history = ButtonFor("History", OpenHistory);
        _viewAccepted = ButtonFor("ViewAccepted", ShowAccepted);
        _acceptFull = ButtonFor("AcceptFull", () => Accept(partial: false, allowCommit: true));
        _acceptPart = ButtonFor("AcceptPart", () => Accept(partial: true, allowCommit: true));
        _preview = ButtonFor("CheckResult", () => Accept(partial: _region is not null, allowCommit: false));
        _undo = ButtonFor("Undo", Undo);
        _branch = ButtonFor("Branch", Branch);
        _pause = ButtonFor("Pause", PauseJob);
        _resume = ButtonFor("Resume", ResumeJob);
        _stop = ButtonFor("Stop", StopJob);
        _textRetry = ButtonFor("TextEditAndRetry", ReopenTextDraft);
        _changes.Content = T("Changes");
        _changes.Checked += (_, _) => Safe(RefreshCanvas);
        _changes.Unchecked += (_, _) => Safe(RefreshCanvas);
        _model.ItemsSource = ProfessionalImageExecutor.Profiles.Select(id => new Choice(id, ModelName(id))).ToArray();
        _model.SelectionChanged += (_, _) => Safe(ChangeModel);
        _pins.SelectionChanged += (_, _) => UpdateCommands();
        AutomationProperties.SetName(_model, T("MainModel"));
        AutomationProperties.SetAutomationId(_model, _sceneRefinement ? "ThrowingGames.Refine.Model" : "ProfessionalImage.MainModel");
        AutomationProperties.SetName(_prompt, T("Prompt"));
        LiterarySpellChecking.Enable(_prompt, T("PromptSpellingLanguage"));
        AutomationProperties.SetName(_pins, T("Pins"));
        AutomationProperties.SetAutomationId(_status, "ProfessionalImage.Status");
        ConfigureTaskPresets();
        ConfigureSelection();
        ConfigureLayers();
        _prompt.TextChanged += (_, _) => { if (Content is not null && !_switchingProjectTool) UpdateCommands(); };
        Content = _sceneRefinement ? BuildSceneRefinementLayout() : BuildLayout();
        Safe(() => SetProject(_sceneRefinement ? null : _store.Current()));
        Loaded += (_, _) => SubscribeBackground(true);
        Unloaded += (_, _) =>
        {
            CancelTextPlacement();
            SubscribeBackground(false);
            SetLaunchActivity(null);
        };
    }

    internal bool CanLeave() => _attempt is null;

    internal bool OpenBackgroundResult(string projectPath, string? operationId = null)
    {
        if (!CanLeave()) return false;
        var project = _store.Open(projectPath, makeCurrent: !_sceneRefinement);
        SetProject(project);
        return operationId is null || ShowCompletedEdit(project, operationId);
    }

    private Window OwnerWindow => Window.GetWindow(this) ?? System.Windows.Application.Current.MainWindow;
    private string T(string key) => _localize("ProfessionalImage." + key);
    private static string ModelName(string id) => ImageGenerationCatalog.Get(id).Name;

    private bool CanCompose(ProfessionalImageProject project, ProfessionalImageCandidate candidate) =>
        candidate.SourceVersionId is null || project.CurrentVersion is { } current &&
        _store.GetLineage(project, current).Any(step => step.Id == candidate.SourceVersionId);

    private Button ButtonFor(string key, Action action)
    {
        var name = T(key);
        var button = MusicWishUi.Button(name, "ProfessionalImage." + key, () => Safe(action));
        AutomationProperties.SetName(button, name);
        AutomationProperties.SetHelpText(button, name);
        button.ToolTip = name;
        ToolTipService.SetShowOnDisabled(button, true);
        return button;
    }

    private void Safe(Action action)
    {
        try { action(); }
        catch (Exception error) { _status.Text = _localize(error.Message); }
    }

    private void SetProject(ProfessionalImageProject? project)
    {
        CancelTextPlacement();
        ResetCanvasWheelZoom();
        _project = project;
        _failedText = project is null ? null : _store.LoadTextDraft(project);
        _candidate = null;
        _viewVersion = null;
        _lastBasisSelection = null;
        ClearSelection();
        _maskPreviews.Clear();
        _observedOperation = null;
        _status.Text = project is null ? T("Start") : "";
        _withoutBackground.IsChecked = false;
        _collapsedLayers.Clear();
        ResetTaskPresets();
        if (_sceneRefinement) SetSceneSelectionMode();
        Refresh();
        RefreshBackground();
    }

    private void Refresh()
    {
        _refreshing = true;
        try
        {
            _projectName.Text = _project?.Name ?? T("Title");
            _model.SelectedItem = _model.Items.Cast<Choice>().FirstOrDefault(choice => choice.Id == _project?.ModelId);
            _pins.Items.Clear();
            if (_project is { } project)
                ShowPins(project);
            RefreshToolExecutor();
            RefreshMoveObjectModelMenu();
        }
        finally { _refreshing = false; }
        RefreshCanvas();
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        var pending = Pending;
        var launchButton = ActiveLaunchButton(pending);
        RefreshObjectPlacement();
        var idle = _attempt is null && pending is null;
        var editing = idle && !ObjectPlacementIsDraft;
        var ready = _project is not null && editing;
        var accepted = _project?.CurrentVersion;
        var workingOnAccepted = _candidate is null && _viewVersion is null;
        var canCompose = _project is { } project && _candidate is { } variant && CanCompose(project, variant);
        _projectControls.IsEnabled = editing;
        _model.IsEnabled = _import.IsEnabled = ready;
        _export.IsEnabled = ready && accepted is not null;
        _pins.IsEnabled = ready;
        _history.IsEnabled = editing && _project is { } withHistory &&
            (withHistory.Candidates.Count > 0 || withHistory.Versions.Count > 0);
        UpdateCanvasToolState(ready, accepted, workingOnAccepted, launchButton == _toolAction);
        _clear.IsEnabled = ready && _region is not null;
        _saveObject.IsEnabled = ready && (CanMarkPixels || _region is null && _candidate is not null);
        _openLibrary.IsEnabled = editing;
        _objectChoices.IsEnabled = ready;
        _pin.IsEnabled = _appearance.IsEnabled = ready && workingOnAccepted && accepted is not null && CanMarkPixels;
        _unpin.IsEnabled = ready && _pins.SelectedItem is Choice;
        _viewAccepted.IsEnabled = _candidate is not null || _viewVersion is not null;
        _viewAccepted.Visibility = _viewAccepted.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        _changes.IsEnabled = canCompose && accepted is not null && _candidate is { } comparison &&
            (comparison.SourceVersionId is not null ||
                accepted.Width == comparison.Width && accepted.Height == comparison.Height);
        _acceptFull.IsEnabled = _preview.IsEnabled = ready && canCompose;
        _acceptPart.IsEnabled = _acceptFull.IsEnabled && _candidate?.SourceVersionId is not null && _region is not null;
        _undo.IsEnabled = ready && accepted?.UndoTargetId is not null;
        _branch.IsEnabled = ready && _viewVersion is not null;
        _acceptFull.ToolTip = _candidate is not null && !canCompose ? T("SourceMismatch") : T("AcceptFull");
        UpdateLayerPanel(ready && workingOnAccepted, _viewVersion ?? accepted);
        RefreshLayerMovement();
        _pause.IsEnabled = pending?.Phase is Models.BackgroundOperationPhase.Running && !pending.UserPaused;
        _resume.IsEnabled = pending?.Phase is Models.BackgroundOperationPhase.Paused or Models.BackgroundOperationPhase.Waiting;
        _stop.IsEnabled = _attempt is not null || pending is { } task &&
            ApplicationBackgroundOperations.Current?.HasLiveOperation(task.Id) == false;
        UpdateCanvasAction();
        UpdateCanvasMouseHint();
        SetLaunchActivity(launchButton);
        RefreshPromptInput();
        if (_sceneRefinement) UpdateSceneRefinement(ready);
    }

}
