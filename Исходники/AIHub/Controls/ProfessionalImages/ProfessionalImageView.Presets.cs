using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ProfessionalImages;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private enum EditTask { Manual, Create, PlaceOverlay, Fill, FullBody, Expand, Background, Remove, Replace, Retouch, Light, Restyle, Cutout }

    private sealed record TaskChoice(EditTask Kind, string Key, string Name)
    {
        public override string ToString() => Name;
    }

    private readonly ComboBox _taskPreset = new();
    private readonly TextBlock _taskPresetHint = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _promptPanel = new();
    private readonly CheckBox _permitPinnedEdit = new() { Visibility = Visibility.Collapsed };
    private readonly Dictionary<EditTask, string> _taskDrafts = [];
    private EditTask _draftTask;
    private bool _switchingProjectTool;

    private TaskChoice SelectedTask => _taskPreset.SelectedItem as TaskChoice ?? (TaskChoice)_taskPreset.Items[0];
    private bool ManualTask => SelectedTask.Kind == EditTask.Manual;
    private bool CreatingTool => SelectedTask.Kind == EditTask.Create;
    private bool ToolUsesModel => SelectedTask.Kind != EditTask.Cutout;
    private ProfessionalImageOperation ToolOperation => CreatingTool ? ProfessionalImageOperation.Generate : ProfessionalImageOperation.Edit;

    private void ConfigureTaskPresets()
    {
        _permitPinnedEdit.Content = new TextBlock { Text = T("ToolAllowPinnedSelection"), TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(_permitPinnedEdit, T("ToolAllowPinnedSelection"));
        AutomationProperties.SetAutomationId(_permitPinnedEdit, "ProfessionalImage.ToolAllowPinnedSelection");
        AutomationProperties.SetAutomationId(_taskPreset, "ProfessionalImage.TaskPreset");
        AutomationProperties.SetName(_taskPreset, T("TaskPreset"));
        AutomationProperties.SetAutomationId(_taskPresetHint, "ProfessionalImage.TaskPresetHint");
        _taskPreset.ItemsSource = new[]
        {
            ChoiceFor(EditTask.Create, "ToolCreate"),
            ChoiceFor(EditTask.Manual, "TaskManual"),
            ChoiceFor(EditTask.PlaceOverlay, "ToolOverlay"),
            ChoiceFor(EditTask.Fill, "ToolFill"),
            ChoiceFor(EditTask.Remove, "TaskRemove"),
            ChoiceFor(EditTask.Replace, "TaskReplace"),
            ChoiceFor(EditTask.Retouch, "TaskRetouch"),
            ChoiceFor(EditTask.Cutout, "ToolCutout"),
            ChoiceFor(EditTask.FullBody, "TaskFullBody"),
            ChoiceFor(EditTask.Expand, "TaskExpand"),
            ChoiceFor(EditTask.Background, "TaskBackground"),
            ChoiceFor(EditTask.Light, "TaskLight"),
            ChoiceFor(EditTask.Restyle, "ToolRestyle")
        };
        _taskPreset.SelectedIndex = 0;
        _taskPreset.SelectionChanged += (_, _) =>
        {
            if (_switchingProjectTool) return;
            _permitPinnedEdit.IsChecked = false;
            _taskDrafts[_draftTask] = _prompt.Text;
            var selected = SelectedTask;
            var fromCustom = _draftTask is EditTask.Manual or EditTask.Create;
            _draftTask = selected.Kind;
            _prompt.Text = _taskDrafts.TryGetValue(_draftTask, out var draft)
                ? draft : _draftTask switch
                {
                    EditTask.Manual or EditTask.Create or EditTask.Fill or EditTask.Cutout => "",
                    EditTask.PlaceOverlay => fromCustom ? _prompt.Text : "",
                    _ => T(selected.Key + "Prompt")
                };
            if (!CreatingTool && _project?.CurrentVersion is not null && !AllowsCanvasExpansion)
                ShowAccepted();
            if (_draftTask == EditTask.Expand && _frameMode is (FrameMode.ObjectOnly or FrameMode.Layers))
            {
                _frameMode = FrameMode.FrameOnly;
                _refreshFrameMode?.Invoke();
            }
            else if (_frameMode == FrameMode.Layers && NeedsArea(_draftTask))
            {
                _frameMode = FrameMode.FrameAndObject;
                _refreshFrameMode?.Invoke();
                _selectTool.IsChecked = true;
            }
            if (_draftTask == EditTask.Expand || DirectPixelTool || ObjectToolActive || TransformActive || WarpActive ||
                NeedsArea(_draftTask) && PanToolActive)
                _selectTool.IsChecked = true;
            RefreshToolExecutor();
            UpdateCommands();
        };

        TaskChoice ChoiceFor(EditTask kind, string key) => new(kind, key, T(key));
    }

    private void ResetTaskPresets()
    {
        _switchingProjectTool = true;
        try
        {
            _draftTask = _project?.CurrentVersion is null ? EditTask.Create : EditTask.Manual;
            SelectCanvasTool(_draftTask);
            _taskDrafts.Clear();
            _prompt.Clear();
        }
        finally { _switchingProjectTool = false; }
    }

    private void SelectCanvasTool(EditTask kind) =>
        _taskPreset.SelectedItem = _taskPreset.Items.Cast<TaskChoice>().Single(choice => choice.Kind == kind);

    private static bool NeedsArea(EditTask task) => task is EditTask.PlaceOverlay or EditTask.Fill or EditTask.Remove or
        EditTask.Replace or EditTask.Retouch or EditTask.Expand or EditTask.Background or EditTask.Cutout;

    private string? TaskSelectionIssue(EditTask task) => task switch
    {
        EditTask.Expand when !IsExpansionSelection => "TaskNeedOutside",
        EditTask.Background or EditTask.Cutout when !CanMarkPixels || _region?.MaskSha256 is null => "TaskNeedObject",
        EditTask.PlaceOverlay or EditTask.Fill or EditTask.Remove or EditTask.Replace or EditTask.Retouch when !CanMarkPixels => "TaskNeedArea",
        _ => null
    };

    private string? ToolInputIssue()
    {
        var task = SelectedTask.Kind;
        if (TaskSelectionIssue(task) is { } issue) return issue;
        if (!ToolUsesModel) return null;
        if (task == EditTask.Replace && _prompt.Text.Contains(T("TaskReplacePlaceholder"), StringComparison.Ordinal))
            return "TaskNeedReplacement";
        return string.IsNullOrWhiteSpace(_prompt.Text) ? "ToolNeedDescription" : null;
    }

    private void UpdateCanvasToolState(bool ready, ProfessionalImageVersion? accepted, bool editingBasis, bool running)
    {
        _taskPreset.IsEnabled = ready;
        var useText = ToolUsesModel && !DirectPixelTool;
        _prompt.IsEnabled = ready && useText;
        _promptPanel.Visibility = useText ? Visibility.Visible : Visibility.Collapsed;
        var task = SelectedTask.Kind;
        var alphaChoice = task is EditTask.Manual or EditTask.Create;
        var opaqueOnly = _project is { } project &&
            !ProfessionalImageExecutor.SupportsTransparency(EffectiveModel(project, ToolOperation));
        if (alphaChoice && opaqueOnly) _withoutBackground.IsChecked = false;
        var alphaHint = T(opaqueOnly ? "IdeogramOpaque" : "WithoutBackgroundHint");
        _withoutBackground.ToolTip = alphaHint;
        AutomationProperties.SetHelpText(_withoutBackground, alphaHint);
        _withoutBackground.Visibility = alphaChoice && !DirectPixelTool ? Visibility.Visible : Visibility.Collapsed;
        _withoutBackground.IsEnabled = ready && alphaChoice && !opaqueOnly;
        _dimensions.IsEnabled = ready && CreatingTool;
        var unsupportedOverlay = opaqueOnly && task == EditTask.PlaceOverlay;
        var contextIssue = !CreatingTool && accepted is null ? "TaskNeedBasis"
            : !CreatingTool && !editingBasis ? "ToolReturnBasis" : unsupportedOverlay ? "IdeogramOpaque" : null;
        var inputIssue = contextIssue ?? (ready ? ToolInputIssue() : null);
        _toolAction.IsEnabled = ready && inputIssue is null && !DirectPixelTool &&
            !LayerSelectionToolActive && !ObjectToolActive && !TransformActive && !WarpActive;
        // Keep the per-tool model menu accessible when the current model cannot produce an alpha layer.
        _toolAction.Visibility = running || _toolAction.IsEnabled || (ready && unsupportedOverlay && !_sceneRefinement)
            ? Visibility.Visible : Visibility.Collapsed;
        var pinsCanBeEdited = _toolAction.IsEnabled && editingBasis && accepted is not null && CanMarkPixels &&
            (task is EditTask.Manual or EditTask.PlaceOverlay or EditTask.Fill or EditTask.Remove or EditTask.Replace or EditTask.Retouch) &&
            _store.ActivePins(_project!, accepted).Any(pin => pin.Region.Intersect(_region!) is not null);
        _permitPinnedEdit.Visibility = pinsCanBeEdited ? Visibility.Visible : Visibility.Collapsed;
        if (!pinsCanBeEdited) _permitPinnedEdit.IsChecked = false;
        _taskPresetHint.Text = _project is null || DirectPixelTool ? "" : inputIssue is { } missing ? T(missing)
            : !ready ? "" : T(task == EditTask.Manual && _region is not null ? "ToolSelectionScope" : SelectedTask.Key + "Hint");
        _taskPresetHint.ToolTip = _taskPresetHint.Text;
        UpdateToolCaption();
    }

    private string ToolCaptionKey() => SelectedTask.Kind switch
    {
        EditTask.Manual => _region is null ? "ToolEditImageAction" : "ToolEditSelectionAction",
        EditTask.Create => _withoutBackground.IsChecked == true ? "ToolCreateLayerAction" : "ToolCreateAction",
        EditTask.PlaceOverlay => "ToolOverlayAction",
        EditTask.Fill => "ToolFillAction",
        EditTask.FullBody => "ToolFullBodyAction",
        EditTask.Expand => "ToolExpandAction",
        EditTask.Background => "ToolBackgroundAction",
        EditTask.Remove => "ToolRemoveAction",
        EditTask.Replace => "ToolReplaceAction",
        EditTask.Retouch => "ToolRetouchAction",
        EditTask.Light => "ToolLightAction",
        EditTask.Restyle => "ToolRestyleAction",
        EditTask.Cutout => "ToolCutoutAction",
        _ => throw new InvalidOperationException()
    };

    private void UpdateToolCaption()
    {
        var name = T(ToolCaptionKey());
        if (AutomationProperties.GetName(_toolAction) == name) return;
        AutomationProperties.SetName(_toolAction, name);
        if (_toolAction.Content is TextBlock label) label.Text = name;
        RefreshToolExecutor();
    }

    private void RefreshToolExecutor()
    {
        if (_sceneRefinement)
            _toolAction.ContextMenu = null;
        else if (ToolUsesModel)
            RefreshModelMenu(ToolOperation, _toolAction);
        else
        {
            _toolAction.ContextMenu = null;
            _toolAction.ToolTip = T("ToolCutoutHint");
            AutomationProperties.SetHelpText(_toolAction, T("ToolCutoutHint"));
        }
    }

    private void ApplyCanvasTool()
    {
        if (!_toolAction.IsEnabled) return;
        if (ToolUsesModel) Start(ToolOperation);
        else ApplyCutout();
    }

    private static ProfessionalImageRegion? FullBodyFrame(ProfessionalImageVersion source, int maximumSide)
    {
        var portraitHeight = (int)Math.Min(maximumSide, (long)source.Width * 16 / 9);
        return portraitHeight > Math.Max(source.Width, source.Height)
            ? new ProfessionalImageRegion(0, 0, source.Width, portraitHeight) : null;
    }

    private static bool IsBackgroundPreset(ProfessionalImageCandidate candidate) =>
        candidate.Provenance.Parameters.GetValueOrDefault("editorPreset") == nameof(EditTask.Background);
}
