using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using Control = System.Windows.Controls.Control;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private readonly bool _sceneRefinement;
    private Button _sceneAdd = null!, _sceneRemove = null!, _sceneSelect = null!;
    private Button _sceneUndo = null!, _sceneRedo = null!;
    private TextBlock _sceneAiLabel = null!, _sceneToolsLabel = null!;
    private FrameworkElement _sceneResults = null!, _sceneActivity = null!;
    private string? _observedSceneId, _observedSceneVersion;
    private bool _observedSceneBusy;
    private readonly Stack<string> _sceneRedoVersions = new();
    private bool _navigatingSceneHistory;

    internal event Action? SceneChanged;
    internal event Action? SceneBusyChanged;
    internal Func<Task>? SaveSceneSetupBeforeWork { get; set; }
    internal bool IsSceneBusy => _attempt is not null || Pending is not null;
    internal ProfessionalImageProject? SceneProject => _project;

    internal void OpenSceneProject(ProfessionalImageProject project) => SetProject(project);

    internal async Task ExportSceneAsync()
    {
        if (!_export.IsEnabled) return;
        if (_candidate is not null || _viewVersion is not null)
        {
            _status.Text = T("ToolReturnBasis");
            return;
        }
        try { await ExportAsync(); }
        catch (OperationCanceledException) { }
        catch (Exception error) { _status.Text = _localize(error.Message); }
    }

    internal void ConfigureScene()
    {
        if (!_sceneRefinement) return;
        Rename(_import, "Import");
        Rename(_sceneAdd, "Add", "+");
        Rename(_sceneRemove, "Remove", "−");
        Rename(_sceneSelect, "SelectMove");
        Rename(_sceneUndo, "Undo", _localize("ThrowingGames.Layout.Undo"));
        Rename(_sceneRedo, "Redo", _localize("ThrowingGames.Layout.Redo"));
        ConfigureSceneObjectMenu();
        _sceneAiLabel.Text = SceneText("AiTools");
        _sceneToolsLabel.Text = SceneText("SimpleTools");
        if (Content is not null) UpdateCommands();

        void Rename(Button button, string key, string? caption = null)
        {
            var label = SceneText(key);
            if (button.Content is TextBlock content) content.Text = caption ?? label;
            button.ToolTip = label;
            AutomationProperties.SetName(button, label);
            AutomationProperties.SetHelpText(button, label);
        }
    }

    private string SceneText(string key) => _localize("ThrowingGames.Refine." + key);

    private Grid BuildSceneRefinementLayout()
    {
        AutomationProperties.SetAutomationId(this, "ThrowingGames.Refine.Editor");
        var root = new Grid { Margin = new(0, 8, 0, 0) };
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });

        _sceneAdd = CreateTool("Add", () => ChooseSceneTool(EditTask.PlaceOverlay), compact: true);
        _sceneRemove = CreateTool("Remove", () => ChooseSceneTool(EditTask.Remove), compact: true);
        _sceneSelect = CreateTool("SelectMove", () => ChooseSceneTool(EditTask.Manual));
        _sceneUndo = CreateTool("Undo", () => NavigateSceneHistory(redo: false));
        _sceneRedo = CreateTool("Redo", () => NavigateSceneHistory(redo: true));
        _sceneAiLabel = GroupLabel("TaskPreset");
        _sceneToolsLabel = GroupLabel("TaskPreset");
        _sceneAiLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _sceneToolsLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        var aiTools = new StackPanel { Margin = new(10, 0, 14, 0) };
        aiTools.Children.Add(_sceneAiLabel);
        aiTools.Children.Add(Row(_sceneAdd, _sceneRemove));
        var simpleTools = new StackPanel();
        simpleTools.Children.Add(_sceneToolsLabel);
        simpleTools.Children.Add(Row(_sceneSelect, _sceneUndo, _sceneRedo));
        var toolbar = new Grid { Margin = new(0, 0, 0, 8) };
        toolbar.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        toolbar.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _import.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        _import.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        _import.VerticalAlignment = VerticalAlignment.Bottom;
        AutomationProperties.SetAutomationId(_import, "ThrowingGames.Refine.Import");
        _model.MaxWidth = 280;
        _model.Margin = new Thickness(6, 0, 0, 0);
        _model.VerticalAlignment = VerticalAlignment.Bottom;
        Add(toolbar, new WrapPanel { VerticalAlignment = VerticalAlignment.Bottom, Children = { _import, _model } }, 0, 0);
        Add(toolbar, aiTools, 0, 1);
        Add(toolbar, simpleTools, 0, 2);
        _projectControls = toolbar;
        root.Children.Add(toolbar);

        ConfigureCanvasWheelZoom();
        var surface = BuildWorkSurface();
        AutomationProperties.SetAutomationId(surface, "ThrowingGames.Refine.Canvas");
        AutomationProperties.SetAutomationId(_workSurface, "ProfessionalImage.CanvasWorkSurface");
        _workSurface.PreviewKeyDown += SceneCanvasKeyDown;
        Add(root, surface, 1, 0);

        var actions = new StackPanel { Margin = new(0, 6, 0, 0) };
        _prompt.MinHeight = 38;
        _prompt.MaxHeight = 80;
        _prompt.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _promptPanel.Children.Add(GroupLabel("Prompt"));
        _promptPanel.Children.Add(_prompt);
        actions.Children.Add(_promptPanel);
        _toolAction.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        actions.Children.Add(Row(_objectChoices, _toolAction));
        _sceneResults = Row(_acceptFull, ButtonFor("Cancel", ShowAccepted));
        actions.Children.Add(_sceneResults);
        ModelControls = _sceneActivity = BuildModelControls();
        actions.Children.Add(_sceneActivity);
        _status.TextWrapping = _hint.TextWrapping = TextWrapping.Wrap;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        actions.Children.Add(_status);
        actions.Children.Add(_hint);
        Add(root, actions, 2, 0);

        // Initial labels are set before opening the scene, when all a11y elements are present.
        ConfigureScene();
        return root;

        Button CreateTool(string key, Action command, bool compact = false)
        {
            var button = ButtonFor("ToolAction", command);
            button.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            AutomationProperties.SetAutomationId(button, "ThrowingGames.Refine." + key);
            if (compact)
            {
                button.Width = button.MinWidth = 38;
                button.Padding = new Thickness(0);
                if (button.Content is TextBlock glyph) glyph.TextWrapping = TextWrapping.NoWrap;
            }
            return button;
        }
    }

    private void ChooseSceneTool(EditTask task)
    {
        CancelMouseToolGesture();
        if (task == EditTask.Remove && DeleteSelectedSceneObject()) return;
        SelectCanvasTool(task);
        SetSceneSelectionMode();
        DrawRegions();
        UpdateCommands();
        if (task == EditTask.Remove && CanMarkPixels) ApplyCanvasTool();
    }

    private void SetSceneSelectionMode(bool transformObject = false)
    {
        _frameMode = FrameMode.FrameOnly;
        _transformTool.IsChecked = transformObject;
        _selectTool.IsChecked = !transformObject;
        if (!transformObject) SelectLayerRows([]);
        _workSurface.Cursor = null;
    }

    private void NavigateSceneHistory(bool redo)
    {
        if (!CanEditGeometry || _project is not { CurrentVersion: { } current } project) return;
        var target = current.UndoTargetId;
        if (redo && !_sceneRedoVersions.TryPeek(out target)) return;
        if (target is null) return;
        CancelMouseToolGesture();
        _navigatingSceneHistory = true;
        try
        {
            _store.SetCurrentVersion(project, target);
            if (redo) _sceneRedoVersions.Pop();
            else _sceneRedoVersions.Push(current.Id);
            SelectCanvasTool(EditTask.Manual);
            SetSceneSelectionMode();
            ShowAccepted();
            _status.Text = "";
        }
        finally { _navigatingSceneHistory = false; }
    }

    private void UpdateSceneRefinement(bool ready)
    {
        var sameScene = _project?.Id == _observedSceneId;
        var edited = sameScene && _project?.CurrentVersionId != _observedSceneVersion;
        if (!sameScene || edited && !_navigatingSceneHistory) _sceneRedoVersions.Clear();
        _observedSceneId = _project?.Id;
        _observedSceneVersion = _project?.CurrentVersionId;
        var editable = ready && AllowsCanvasExpansion;
        var canAdd = _project is not { } currentProject ||
            ProfessionalImageExecutor.SupportsTransparency(EffectiveModel(currentProject, "Edit.PlaceOverlay"));
        _import.IsEnabled = _sceneRemove.IsEnabled = _sceneSelect.IsEnabled = editable;
        _sceneAdd.IsEnabled = editable && canAdd;
        var addHint = canAdd ? SceneText("Add") : T("IdeogramOpaque");
        _sceneAdd.ToolTip = addHint;
        AutomationProperties.SetHelpText(_sceneAdd, addHint);
        _sceneUndo.IsEnabled = editable && _project?.CurrentVersion?.UndoTargetId is not null;
        _sceneRedo.IsEnabled = editable && _sceneRedoVersions.Count > 0;
        _promptPanel.Visibility = SelectedTask.Kind == EditTask.PlaceOverlay && editable && canAdd
            ? Visibility.Visible : Visibility.Collapsed;
        _toolAction.Visibility = SelectedTask.Kind != EditTask.Manual && _toolAction.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        _sceneResults.Visibility = _candidate is null && _viewVersion is null ? Visibility.Collapsed : Visibility.Visible;
        _acceptFull.Visibility = _candidate is null ? Visibility.Collapsed : Visibility.Visible;
        _sceneActivity.Visibility = Pending is not null || _preparingLaunchButton is not null ? Visibility.Visible : Visibility.Collapsed;
        SetActive(_sceneAdd, EditTask.PlaceOverlay);
        SetActive(_sceneRemove, EditTask.Remove);
        SetActive(_sceneSelect, EditTask.Manual, !TransformActive);
        _hint.Text = editable ? SelectedTask.Kind switch
        {
            EditTask.PlaceOverlay when !canAdd => addHint,
            EditTask.PlaceOverlay when !CanMarkPixels => SceneText("DrawingAreaHelp"),
            EditTask.Remove when !CanMarkPixels => T("TaskNeedArea"),
            EditTask.Manual when TransformActive => SceneText("ObjectTransformHelp"),
            EditTask.Manual => SceneText("SelectionHelp"),
            _ => ""
        } : "";
        AutomationProperties.SetName(_workSurface, _hint.Text);

        if (edited) SceneChanged?.Invoke();
        var busy = IsSceneBusy;
        if (busy == _observedSceneBusy) return;
        _observedSceneBusy = busy;
        SceneBusyChanged?.Invoke();

        void SetActive(Button button, EditTask task, bool allowed = true)
        {
            var selected = allowed && AllowsCanvasExpansion && SelectedTask.Kind == task;
            button.SetResourceReference(Control.BorderBrushProperty, selected ? "AccentBrush" : "LineBrush");
        }
    }
}
