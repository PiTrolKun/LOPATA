using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.VideoEditor;
using Orientation = System.Windows.Controls.Orientation;
using CheckBox = System.Windows.Controls.CheckBox;
using Brushes = System.Windows.Media.Brushes;
using TabControl = System.Windows.Controls.TabControl;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private TabItem _narrationTab = null!, _propertiesTab = null!, _effectsTab = null!;

    private void BuildLayout()
    {
        var container = new Grid(); Content = container;
        var root = _workspace = new Grid { Margin = new(14) }; container.Children.Add(root);
        _expandedHost = new Grid { Visibility = Visibility.Collapsed }; container.Children.Add(_expandedHost);
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new(3, GridUnitType.Star), MinHeight = 260 });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new() { Height = new(1.6, GridUnitType.Star), MinHeight = 135 });
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var top = new WrapPanel(); root.Children.Add(top);
        top.Children.Add(B("Import", () => Safe(ImportAsync))); top.Children.Add(B("OpenProject", () => Safe(OpenProjectAsync))); top.Children.Add(B("Save", () => Save(false))); top.Children.Add(B("SaveAs", () => Save(true))); top.Children.Add(B("Recovery", () => Safe(RecoverAsync)));
        top.Children.Add(B("Canvas", CanvasSettings)); top.Children.Add(B("Export", () => Safe(ExportAsync)));
        BindMenu(top, menu => { foreach (UIElement control in top.Children) AddControlMenuItem(menu, control); });
        var upper = new Grid { Margin = new(0, 5, 0, 10) }; Grid.SetRow(upper, 1); root.Children.Add(upper);
        upper.ColumnDefinitions.Add(new() { Width = new(3, GridUnitType.Star) }); upper.ColumnDefinitions.Add(new() { Width = new(7) }); upper.ColumnDefinitions.Add(new() { Width = new(2, GridUnitType.Star), MinWidth = 330 });
        var video = _previewDock = new DockPanel { Margin = new(0, 0, 8, 0) }; upper.Children.Add(video);
        var transportArea = new VideoEditorToolGroups { Margin = new(0, 6, 0, 0) };
        var transportScroll = new ScrollViewer { Content = transportArea, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        DockPanel.SetDock(transportScroll, Dock.Bottom);
        video.Children.Add(transportScroll);
        _clock.Margin = new(6, 0, 6, 0);
        AutomationProperties.SetAutomationId(_clock, "VideoEditor.Clock");
        Tools(transportArea, "GroupPlayback", B("Beginning", () => Safe(() => SeekAsync(0))),
            B("PreviousFrame", () => QueueFrameStep(-1)), B("Play", () => Safe(ToggleAsync)), B("NextFrame", () => QueueFrameStep(1)), _clock);
        ToggleStyle(_subtitles, "PreviewSubtitles"); Help(_subtitleTracks, "SubtitleTrackChoice");
        _subtitles.Content = null;
        _subtitleTracks.Width = 126;
        Tools(transportArea, "GroupSubtitles", _subtitles, _subtitleTracks);
        _subtitleTracks.SelectionChanged += (_, _) => { if (_changingTrack) return; _subtitleFilter = _subtitleTracks.SelectedValue as string; Safe(RefreshPreviewAsync); };
        ToggleStyle(_framing, "FrameMode");
        _framing.Content = null;
        AutomationProperties.SetAutomationId(_framing, "VideoEditor.FrameMode");
        Tools(transportArea, "GroupFraming", _framing, B("FrameFill", () => FrameFit(true)), B("FrameFit", () => FrameFit(false)),
            CompactButton("Transform", "TransformShort", TransformClip));
        var frame = _previewFrame = new Border { Background = Brushes.Black, Child = _preview, BorderThickness = new(1) }; frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush"); video.Children.Add(frame);
        var splitter = new GridSplitter { Width = 5, HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch }; Grid.SetColumn(splitter, 1); upper.Children.Add(splitter);
        var tabs = new TabControl(); Grid.SetColumn(tabs, 2); upper.Children.Add(tabs);
        var narration = new Grid { Margin = new(10) }; narration.RowDefinitions.Add(new() { Height = GridLength.Auto }); narration.RowDefinitions.Add(new() { Height = GridLength.Auto }); narration.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star), MinHeight = 80 }); narration.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var tools = new WrapPanel(); narration.Children.Add(tools);
        tools.Children.Add(B("Detect", () => Safe(async () => await RunWorkAsync("detect")))); tools.Children.Add(B("AddFragment", AddFragment)); tools.Children.Add(B("SplitFragment", SplitFragment)); tools.Children.Add(B("MergeFragment", MergeFragment));
        ToggleStyle(_follow, "FollowText"); tools.Children.Add(Group(_follow));
        Grid.SetRow(_segments, 1); narration.Children.Add(_segments); Help(_segments, "Segments"); AutomationProperties.SetAutomationId(_segments, "VideoEditor.Segments");
        Grid.SetRow(_script, 2); narration.Children.Add(_script); Help(_script, "Script"); AutomationProperties.SetAutomationId(_script, "VideoEditor.Script");
        var speech = new StackPanel { Margin = new(0, 8, 0, 0) }; Grid.SetRow(speech, 3); narration.Children.Add(speech);
        speech.Children.Add(new TextBlock { Text = T("Brief") }); speech.Children.Add(_brief); Help(_brief, "Brief");
        var ai = new WrapPanel { Margin = new(0, 6, 0, 0) }; speech.Children.Add(ai);
        ai.Children.Add(Group(GroupName("TextTools"), B("AnalyzeSelected", () => Safe(async () => await RunWorkAsync("analyze", selected: true))), B("AnalyzeAll", () => Safe(async () => await RunWorkAsync("analyze")))));
        ai.Children.Add(Group(GroupName("SpeechTools"), B("VoiceSettings", VoiceSettings), B("SpeakSelected", () => Safe(async () => await RunWorkAsync("speech", selected: true))), B("SpeakFragments", () => Safe(async () => await RunWorkAsync("speech"))), B("SpeakWhole", () => Safe(async () => await RunWorkAsync("speech", whole: true)))));
        AutomationProperties.SetAutomationId(_voiceSummary, "VideoEditor.SelectedNarrator");
        ai.Children.Add(_voiceSummary); UpdateVoiceSummary();
        tabs.Items.Add(_narrationTab = new TabItem { Header = T("Narration"), Content = new ScrollViewer { Content = narration, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        tabs.Items.Add(_propertiesTab = new TabItem { Header = T("Properties"), Content = new ScrollViewer { Content = _properties, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
        var materials = new DockPanel { Margin = new(8) }; var add = new WrapPanel(); DockPanel.SetDock(add, Dock.Top); materials.Children.Add(add);
        add.Children.Add(B("InsertMaterial", InsertMaterial)); add.Children.Add(B("GenerateSvg", () => Safe(GenerateSvgAsync))); add.Children.Add(B("EditSvg", EditSelectedSvg)); add.Children.Add(B("ImportSrt", ImportSrt)); add.Children.Add(B("Relink", () => Safe(RelinkAsync)));
        _materials.MouseDoubleClick += (_, _) => InsertMaterial(); Help(_materials, "Materials"); materials.Children.Add(_materials); tabs.Items.Add(new TabItem { Header = T("Materials"), Content = materials });
        tabs.Items.Add(_effectsTab = BuildEffectsTab());
        var toolbar = new ScrollViewer { Content = BuildTimelineToolbar(), MaxHeight = 158,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false };
        // Leave room for both the player and the timeline when tool groups wrap in a small window.
        root.SizeChanged += (_, e) =>
        {
            var reserved = root.RowDefinitions[0].ActualHeight + root.RowDefinitions[1].MinHeight +
                root.RowDefinitions[3].MinHeight + root.RowDefinitions[4].ActualHeight;
            toolbar.MaxHeight = Math.Clamp(e.NewSize.Height - reserved, 80, 158);
        };
        Grid.SetRow(toolbar, 2);
        root.Children.Add(toolbar);
        var timelineHost = new Grid { ClipToBounds = true }; Grid.SetRow(timelineHost, 3); root.Children.Add(timelineHost);
        _timelineScroll = new ScrollViewer { Content = _timeline, HorizontalContentAlignment = System.Windows.HorizontalAlignment.Left, VerticalContentAlignment = VerticalAlignment.Top,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        timelineHost.Children.Add(_timelineScroll);
        _timeline.AttachViewport(_timelineScroll);
        System.Windows.Controls.Button addTrack = null!;
        addTrack = B("AddTrack", () => OpenMenu(addTrack, PlacementMode.Bottom, TrackCreationMenu));
        addTrack.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        addTrack.VerticalAlignment = VerticalAlignment.Top;
        addTrack.MinHeight = 0; addTrack.Height = 25; addTrack.FontSize = 12;
        addTrack.Padding = new(8, 1, 8, 1); addTrack.Margin = new(4, 2, 0, 0);
        var trackButtonScroll = new TranslateTransform();
        addTrack.RenderTransform = trackButtonScroll;
        _timelineScroll.ScrollChanged += (_, _) =>
        {
            trackButtonScroll.X = -_timelineScroll.HorizontalOffset;
            trackButtonScroll.Y = -_timelineScroll.VerticalOffset;
        };
        BindMenu(addTrack, TrackCreationMenu);
        timelineHost.Children.Add(addTrack);
        var bottom = new StackPanel { Margin = new(0, 5, 0, 0) }; Grid.SetRow(bottom, 4); root.Children.Add(bottom);
        var progressRow = new DockPanel { MinHeight = 4 };
        DockPanel.SetDock(_exportPercent, Dock.Right);
        progressRow.Children.Add(_exportPercent);
        progressRow.Children.Add(_progress);
        System.Windows.Automation.AutomationProperties.SetAutomationId(_progress, "VideoEditor.ExportProgress");
        System.Windows.Automation.AutomationProperties.SetAutomationId(_exportPercent, "VideoEditor.ExportPercent");
        bottom.Children.Add(progressRow);
        var operation = new WrapPanel(); bottom.Children.Add(operation);
        operation.Children.Add(OperationButton("Pause", System.Windows.Media.Color.FromRgb(212, 136, 25), () => Safe(async () => { if (ApplicationBackgroundOperations.Current is {} c && c.State?.Kind == VideoWork.Kind) await c.PauseAsync(); })));
        operation.Children.Add(OperationButton("Resume", System.Windows.Media.Color.FromRgb(39, 155, 94), () => Safe(async () => { if (ApplicationBackgroundOperations.Current is {} c && c.State?.Kind == VideoWork.Kind) await c.ResumeAsync(_lifetime.Token); })));
        operation.Children.Add(OperationButton("Cancel", System.Windows.Media.Color.FromRgb(218, 73, 82), () => Safe(async () => { _localOperationCancel?.Cancel(); if (ApplicationBackgroundOperations.Current is {} c && c.State?.Kind == VideoWork.Kind) { await c.PauseAsync(); c.DiscardPending(); } })));
        BindMenu(operation, menu => { foreach (UIElement control in operation.Children) AddControlMenuItem(menu, control); });
        bottom.Children.Add(_status);
    }
}
