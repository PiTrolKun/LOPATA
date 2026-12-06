using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AIHub.Services.VideoEditor;
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using CheckBox = System.Windows.Controls.CheckBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using ListBox = System.Windows.Controls.ListBox;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    internal ContextMenu? ActiveEditorMenu { get; private set; }

    private ContextMenu EditorMenu(FrameworkElement target)
    {
        var menu = new ContextMenu { PlacementTarget = target };
        menu.SetResourceReference(StyleProperty, typeof(ContextMenu));
        menu.Opened += (_, _) => ActiveEditorMenu = menu;
        menu.Closed += (_, _) => { if (ActiveEditorMenu == menu) ActiveEditorMenu = null; };
        return menu;
    }

    private void BindMenu(FrameworkElement target, Action<ContextMenu> build)
    {
        var menu = EditorMenu(target);
        menu.Opened += (_, _) => { menu.Items.Clear(); build(menu); };
        target.ContextMenu = menu;
    }

    private void OpenMenu(FrameworkElement target, PlacementMode placement, Action<ContextMenu> build)
    {
        if (ActiveEditorMenu is { } open) open.IsOpen = false;
        var menu = EditorMenu(target);
        menu.Placement = placement;
        build(menu);
        ActiveEditorMenu = menu;
        menu.IsOpen = true;
    }

    private MenuItem MenuItemFor(ContextMenu menu, string text, string key)
    {
        var item = new MenuItem { Header = text, Style = (Style)FindResource("VideoEditor.MenuItem") };
        AutomationProperties.SetAutomationId(item, "VideoEditor.Menu." + key);
        menu.Items.Add(item);
        return item;
    }

    private void AddMenuItem(ContextMenu menu, string key, Action action, bool enabled = true)
    {
        var item = MenuItemFor(menu, T(key), key);
        item.IsEnabled = enabled;
        item.Click += (_, _) => { try { action(); } catch (Exception error) { _status.Text = Error(error); } };
    }

    private void AddControlMenuItem(ContextMenu menu, UIElement control)
    {
        var id = AutomationProperties.GetAutomationId(control);
        if (!id.StartsWith("VideoEditor.", StringComparison.Ordinal)) return;
        var key = id["VideoEditor.".Length..];
        if (control is Button button)
            AddMenuItem(menu, key, () => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), button.IsEnabled);
        else if (control is CheckBox toggle)
        {
            var item = MenuItemFor(menu, T(key), key);
            item.IsCheckable = true;
            item.IsChecked = toggle.IsChecked == true;
            item.IsEnabled = toggle.IsEnabled;
            item.Click += (_, _) => { toggle.IsChecked = item.IsChecked; toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); };
        }
    }

    private void TrackCreationMenu(ContextMenu menu)
    {
        AddMenuItem(menu, "AddVideo", () => AddTrack("video"), !_busy && Project.Tracks.Count < 256);
        AddMenuItem(menu, "AddAudio", () => AddTrack("audio"), !_busy && Project.Tracks.Count < 256);
        AddMenuItem(menu, "ImportSrt", ImportSrt, !_busy);
    }

    private void OpenTimelineMenu(VideoTimelineContext context) => OpenMenu(_timeline, PlacementMode.MousePoint, menu =>
    {
        if (context.TrackCorner) { TrackCreationMenu(menu); return; }
        if (context.Block is { } block) { ClipMenu(menu, block, context); return; }
        if (context.TrackId is { } id && context.TrackHeader)
        {
            TrackMenu(menu, Project.Tracks.Single(track => track.Id == id), context.Point);
            return;
        }
        if (context.SubtitleRow is { } row && context.TrackHeader)
        {
            var first = Project.Narration.First(cue => VideoSubtitles.RowKey(cue) == row);
            AddMenuItem(menu, "PreviewSubtitleRow", () => _subtitleTracks.SelectedValue = TrackKey(first));
            AddMenuItem(menu, "SubtitleAutomaticTiming", ResetSelectedSubtitleTiming, !_busy);
            AddMenuItem(menu, "ImportSrt", ImportSrt, !_busy);
            return;
        }
        AddMenuItem(menu, "SeekHere", () => Safe(() => SeekAsync(context.Time)));
        if (context.Ruler)
        {
            AddMenuItem(menu, "PreviousFrame", () => QueueFrameStep(-1));
            AddMenuItem(menu, "NextFrame", () => QueueFrameStep(1));
        }
        else
        {
            AddMenuItem(menu, "PasteHere", () => PasteClipsAt(context.Time), !_busy && !_copiedClips.Empty);
            AddMenuItem(menu, "SelectAllTimeline", _timeline.SelectAll);
            menu.Items.Add(new Separator());
            TrackCreationMenu(menu);
        }
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "FitProjectTimeline", () => FitTimeline(false));
        AddMenuItem(menu, "FitSelectedTimeline", () => FitTimeline(true), _timeline.Selection.Count > 0);
    });

    private void ClipMenu(ContextMenu menu, VideoTimelineBlock block, VideoTimelineContext context)
    {
        var track = context.TrackId is { } id ? Project.Tracks.Single(t => t.Id == id) : null;
        var selection = _timeline.Selection.Items;
        var clips = VideoSelectionEditing.Clips(Project, selection, requireUnlocked: false).ToHashSet();
        var editable = !_busy && !Project.Tracks.Any(t => t.Locked && t.Clips.Any(clips.Contains));
        if (block.Item.Subtitle)
        {
            AddMenuItem(menu, "FragmentSettings", FragmentSettings, !_busy);
            AddMenuItem(menu, "EditSubtitleText", () => { ShowEditorTab(_narrationTab); _script.Focus(); });
            AddMenuItem(menu, "SubtitleAutomaticTiming", ResetSelectedSubtitleTiming, !_busy);
        }
        else if (track is not null)
        {
            if (track.Kind == "audio")
                AddMenuItem(menu, "ClipVolumeMenu", () => Safe(() => OpenVolumeAsync(track.Id, block.Item.Id, context.Point)));
            AddMenuItem(menu, "Properties", () => ShowEditorTab(_propertiesTab));
            if (track.Kind == "video")
                AddMenuItem(menu, "Transform", TransformClip, editable && _timeline.Selection.Count == 1 && Selected(Project)?.AssetId is not null);
                AddMenuItem(menu, "GlTransition", () => Safe(ChooseGlTransitionAsync), editable);
                if (Selected(Project)?.AssetId is { } particleAssetId && Project.Asset(particleAssetId).Particle is not null)
                    AddMenuItem(menu, "EditParticles", () => Safe(EditParticlesAsync), editable && _timeline.Selection.Count == 1);
            AddMenuItem(menu, "ResetFadeIn", () => ResetFade(block.Item.Id, VideoEnvelopeHandle.FadeIn), editable);
            AddMenuItem(menu, "ResetFadeOut", () => ResetFade(block.Item.Id, VideoEnvelopeHandle.FadeOut), editable);
            if (clips.Any(clip => clip.LinkId is not null))
                AddMenuItem(menu, "Unlink", UnlinkSelection, editable);
        }
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "SeekClipStart", () => Safe(() => SeekAsync(block.Start)));
        AddMenuItem(menu, "MoveSelectionNewTrack", _timeline.MoveToNewTrack,
            editable && VideoTrackMoves.Plan(Project, selection, block.Item, null, true).CreatesTracks);
        AddMenuItem(menu, "Split", SplitSelection, editable);
        AddTrimMenuItems(menu, editable);
        AddMenuItem(menu, "FitSelectedTimeline", () => FitTimeline(true));
        menu.Items.Add(new Separator());
        AddMenuItem(menu, "Copy", CopyClips);
        AddMenuItem(menu, "Duplicate", DuplicateClip, editable);
        AddMenuItem(menu, "Delete", DeleteClip, editable);
    }

    private void TrackMenu(ContextMenu menu, VideoTrack track, System.Windows.Point point)
    {
        var audio = track.Kind == "audio";
        AddMenuItem(menu, "TrackProperties", () => ShowEditorTab(_propertiesTab));
        if (audio) AddMenuItem(menu, "TrackVolumeMenu", () => Safe(() => OpenVolumeAsync(track.Id, null, point)));
        AddMenuItem(menu, audio ? track.Muted ? "UnmuteTrack" : "Mute" : track.Hidden ? "ShowTrack" : "Hide",
            () => Edit(project =>
            {
                var target = project.Tracks.Single(item => item.Id == track.Id);
                if (audio) target.Muted = !target.Muted;
                else target.Hidden = !target.Hidden;
            }), !_busy);
        AddMenuItem(menu, track.Locked ? "UnlockTrack" : "Lock", () => Edit(project =>
        {
            var target = project.Tracks.Single(item => item.Id == track.Id);
            target.Locked = !target.Locked;
        }), !_busy);
        AddMenuItem(menu, "SelectTrackClips", () => _timeline.SelectItems(track.Clips.Select(clip => new VideoItemId(clip.Id))), track.Clips.Count > 0);
        AddMenuItem(menu, "CloseGaps", CloseTrackGaps, !_busy && !track.Locked && track.Clips.Count > 0);
        menu.Items.Add(new Separator());
        TrackCreationMenu(menu);
    }

    private void AddTrimMenuItems(ContextMenu menu, bool editable = true)
    {
        AddMenuItem(menu, "TrimStartAtCursor", () => TrimToCursor(true), editable && CanTrim(true));
        AddMenuItem(menu, "TrimEndAtCursor", () => TrimToCursor(false), editable && CanTrim(false));
    }

    private void ResetFade(string clipId, VideoEnvelopeHandle handle)
    {
        if (VideoClipEnvelopes.Begin(Project, clipId, handle) is not { Initial: > 0 } fade) return;
        Edit(project => VideoClipEnvelopes.Apply(project, fade.At(0)));
    }

    private void ResetSelectedSubtitleTiming()
    {
        var ids = SelectedFragments();
        if (ids.Length > 0) Edit(project => VideoSubtitles.ResetRanges(project, ids));
    }

    private void ShowEditorTab(TabItem tab)
    {
        if (PreviewExpanded) Safe(() => SetPreviewExpandedAsync(false));
        tab.IsSelected = true;
    }

    private void SetupEditorMenus()
    {
        _timeline.MenuRequested += OpenTimelineMenu;
        _preview.MenuRequested += () => OpenMenu(_preview, PlacementMode.MousePoint, menu =>
        {
            AddMenuItem(menu, "Play", () => Safe(ToggleAsync));
            AddMenuItem(menu, "Beginning", () => Safe(() => SeekAsync(0)));
            AddMenuItem(menu, "PreviousFrame", () => QueueFrameStep(-1));
            AddMenuItem(menu, "NextFrame", () => QueueFrameStep(1));
            AddMenuItem(menu, PreviewExpanded ? "CollapsePreview" : "ExpandPreview", () => Safe(() => SetPreviewExpandedAsync(!PreviewExpanded)));
            AddControlMenuItem(menu, _subtitles);
            AddControlMenuItem(menu, _framing);
        });
        SelectRowForMenu(_materials);
        SelectRowForMenu(_segments);
        BindMenu(_materials, menu =>
        {
            var asset = _materials.SelectedItem as VideoAsset;
            AddMenuItem(menu, "InsertMaterial", InsertMaterial, !_busy && asset is not null);
            AddMenuItem(menu, "Relink", () => Safe(RelinkAsync), !_busy && asset is not null);
            AddMenuItem(menu, "EditSvg", EditSelectedSvg, asset?.Kind == "svg");
            AddMenuItem(menu, "Import", () => Safe(ImportAsync), !_busy);
            AddMenuItem(menu, "ImportSrt", ImportSrt, !_busy);
        });
        BindMenu(_segments, menu =>
        {
            var selected = SelectedFragments().Length > 0;
            AddMenuItem(menu, "FragmentSettings", FragmentSettings, selected && !_busy);
            AddMenuItem(menu, "SubtitleAutomaticTiming", ResetSelectedSubtitleTiming, selected && !_busy);
            AddMenuItem(menu, "SplitFragment", SplitFragment, selected && !_busy);
            AddMenuItem(menu, "MergeFragment", MergeFragment, selected && !_busy);
            AddMenuItem(menu, "SpeakSelected", () => Safe(() => RunWorkAsync("speech", selected: true)), selected && !_busy);
            AddMenuItem(menu, "AddFragment", AddFragment, !_busy);
        });
        BindMenu(_properties, menu =>
        {
            var apply = _properties.Children.OfType<Button>().FirstOrDefault(button => AutomationProperties.GetAutomationId(button) == "VideoEditor.Apply");
            if (apply is not null) AddControlMenuItem(menu, apply);
            AddMenuItem(menu, "ResetPropertyFields", ShowProperties);
        });
        TextMenu(_script);
        TextMenu(_brief);
    }

    private void TextMenu(TextBox input) => BindMenu(input, menu =>
    {
        foreach (var (key, command) in new[] {
            ("TextCut", ApplicationCommands.Cut), ("Copy", ApplicationCommands.Copy), ("Paste", ApplicationCommands.Paste),
            ("TextSelectAll", ApplicationCommands.SelectAll) })
        {
            var item = MenuItemFor(menu, T(key), key);
            item.Command = command;
            item.CommandTarget = input;
        }
    });

    private static void SelectRowForMenu(ListBox list)
    {
        list.PreviewMouseRightButtonDown += (_, e) =>
        {
            if (e.OriginalSource is DependencyObject origin && ItemsControl.ContainerFromElement(list, origin) is ListBoxItem row &&
                !row.IsSelected)
            {
                list.SelectedItems.Clear();
                row.IsSelected = true;
            }
        };
    }
}
