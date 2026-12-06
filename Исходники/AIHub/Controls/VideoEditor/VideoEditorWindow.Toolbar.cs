using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Automation;
using AIHub.Services.VideoEditor;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private Button? _playButton;
    private bool? _playIconState;
    private void Help(FrameworkElement control, string key)
    {
        control.ToolTip = VideoEditorCommands.Tip(key, T); AutomationProperties.SetName(control, T(key)); ToolTipService.SetShowOnDisabled(control, true);
        if (string.IsNullOrEmpty(AutomationProperties.GetAutomationId(control))) AutomationProperties.SetAutomationId(control, "VideoEditor." + key);
    }
    private void ToggleStyle(CheckBox control, string key)
    {
        control.Content = T(key); control.Margin = new(4, 0, 7, 4); control.FontSize = 12;
        control.HorizontalAlignment = System.Windows.HorizontalAlignment.Left; control.HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left;
        control.VerticalAlignment = VerticalAlignment.Center; Help(control, key);
    }
    private Border Group(params UIElement[] controls)
    {
        var panel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var control in controls) panel.Children.Add(control);
        var border = new Border { Child = panel, BorderThickness = new(0, 0, 1, 0), Padding = new(0, 0, 6, 0), Margin = new(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush"); return border;
    }
    private TextBlock GroupName(string key) => new() { Text = T(key), VerticalAlignment = VerticalAlignment.Center, FontSize = 12, Margin = new(3, 0, 7, 4) };
    private VideoEditorToolGroups BuildTimelineToolbar()
    {
        var toolbar = new VideoEditorToolGroups();
        Button trim = null!;
        trim = B("TrimAtCursor", () => OpenMenu(trim, PlacementMode.Bottom, menu => AddTrimMenuItems(menu, !_busy)));
        BindMenu(trim, menu => AddTrimMenuItems(menu, !_busy));
        Tools(toolbar, "GroupEditing", B("Undo", () => Undo(false)), B("Redo", () => Undo(true)), B("Split", SplitSelection),
            trim, B("Delete", DeleteClip), B("Copy", CopyClips), B("Paste", PasteClips), B("Duplicate", DuplicateClip));

        var snap = new CheckBox { IsChecked = true };
        ToggleStyle(snap, "Snap");
        snap.Click += (_, _) => _timeline.Snap = snap.IsChecked == true;
        Tools(toolbar, "GroupPlacement", snap, B("Unlink", UnlinkSelection), B("CloseGaps", CloseTrackGaps),
            B("Freeze", FreezeSelected));
        Tools(toolbar, "GroupOverlays", B("TitleClip", AddTitle), B("Effects", () => ShowEditorTab(_effectsTab)));

        BuildSelectionControls();
        Tools(toolbar, "GroupAudio",
            CompactButton("ImportLopataSong", "ImportLopataSongShort", () => Safe(() => ImportSongAsync(false))),
            CompactButton("ImportExternalSong", "ImportExternalSongShort", () => Safe(() => ImportSongAsync(true))),
            B("CreateBackgroundMusic", () => Safe(() => RunWorkAsync("music"))), _stretchAudio);
        var box = new CheckBox();
        ToggleStyle(box, "BoxSelect");
        box.Click += (_, _) => _timeline.BoxSelectionMode = _segments.BoxSelectionMode = box.IsChecked == true;
        ToggleStyle(_spacing, "SeparateSeries");
        _spacing.Click += (_, _) => ToggleSpacing();
        Tools(toolbar, "GroupSelection", _linkedSelection, _seriesSelection, box, _spacing);

        Help(_timelineZoom, "Zoom");
        _timelineZoom.ValueChanged += (_, _) => { _timeline.Zoom = _timelineZoom.Value; _timeline.Refresh(); };
        Tools(toolbar, "GroupScale", _timelineZoom,
            B("FitProjectTimeline", () => FitTimeline(false)), B("FitSelectedTimeline", () => FitTimeline(true)));
        return toolbar;
    }
    private void UpdatePlayIcon()
    {
        if (_playButton is null || _playIconState == _playing) return;
        _playIconState = _playing; _playButton.Content = VideoEditorCommands.Icon(_playing ? "PauseGlyph" : "Play", _playButton);
    }
}
