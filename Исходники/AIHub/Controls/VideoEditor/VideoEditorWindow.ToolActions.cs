using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using AIHub.Services.VideoEditor;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using CheckBox = System.Windows.Controls.CheckBox;
using Slider = System.Windows.Controls.Slider;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoEditorWindow
{
    private readonly Slider _timelineZoom = new()
        { Minimum = 5, Maximum = 250, Value = 55, Width = 100, Margin = new(4), VerticalAlignment = VerticalAlignment.Center };
    private ScrollViewer _timelineScroll = null!;

    private void AddTrack(string kind)
    {
        Edit(project =>
        {
            if (project.Tracks.Count >= 256) throw new InvalidOperationException("VideoEditor.MoveTrackLimit");
            var title = T(kind == "video" ? "VideoTrack" : "AudioTrack");
            var number = project.Tracks.Count(track => track.Kind == kind);
            string name;
            do { name = title + " " + ++number; }
            while (project.Tracks.Any(track => track.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
            var added = new VideoTrack { Kind = kind, Name = name };
            project.Tracks.Insert(VideoTrackMoves.InsertionIndex(project.Tracks, kind), added);
            _timeline.SelectTrack(added.Id);
        });
    }

    private void CloseTrackGaps() => Edit(project =>
    {
        var track = project.Tracks.FirstOrDefault(track => track.Id == _timeline.SelectedTrack);
        if (track is null || track.Locked) return;
        double at = 0;
        foreach (var clip in track.Clips.OrderBy(clip => clip.Start).ToArray())
        {
            VideoEditing.Move(project, clip.Id, at);
            at += clip.Duration;
        }
    });

    private void FreezeSelected() => Edit(project =>
    {
        var clip = Selected(project);
        if (clip?.AssetId is not { } id || project.Asset(id).Kind != "video" || clip.Freeze ||
            project.Tracks.Any(track => track.Locked && track.Clips.Contains(clip))) return;
        var lastFrame = Math.Max(0, clip.Duration - 1 / project.Fps);
        clip.SourceIn += Math.Clamp(_position - clip.Start, 0, lastFrame) * clip.Speed;
        clip.Freeze = true;
    });

    private void AddTitle() => Edit(project =>
    {
        if (project.Tracks.Count >= 256) throw new InvalidOperationException("VideoEditor.MoveTrackLimit");
        var track = new VideoTrack { Kind = "video", Name = T("TitleClip") };
        track.Clips.Add(new() { Text = T("TitleText"), Start = _position });
        project.Tracks.Add(track);
    });

    private bool CanTrim(bool start) => _timeline.Blocks().Any(block => _timeline.Selection.Contains(block.Item) &&
        block.Start < _position && _position < block.End && (start ? block.End - _position : _position - block.Start) >= 1 / Project.Fps);

    private void TrimToCursor(bool start)
    {
        if (!CanTrim(start)) return;
        var items = _timeline.Selection.Items.ToArray();
        Edit(project => VideoSelectionEditing.TrimAtCursor(project, items, _position, start));
    }

    private void FitTimeline(bool selection)
    {
        var width = _timelineScroll.ViewportWidth - _timeline.TrackHeaderWidth - 16;
        if (width <= 0) return;
        var blocks = selection ? _timeline.Blocks().Where(block => _timeline.Selection.Contains(block.Item)).ToArray() : [];
        if (selection && blocks.Length == 0) return;
        var start = blocks.Length > 0 ? blocks.Min(block => block.Start) : 0;
        var end = blocks.Length > 0 ? blocks.Max(block => block.End) : Project.Duration;
        var zoom = width / Math.Max(1 / Project.Fps, end - start);
        _timelineZoom.Minimum = Math.Min(5, zoom);
        _timelineZoom.Value = Math.Min(_timelineZoom.Maximum, zoom);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => _timelineScroll.ScrollToHorizontalOffset(Math.Max(0, start * _timeline.Zoom - 8)));
    }

    private Expander Tools(VideoEditorToolGroups panel, string key, params UIElement[] controls)
    {
        var group = panel.Add(key, T(key), T("Tip.ToolGroup"), controls);
        BindMenu(group, menu =>
        {
            foreach (var control in controls)
                AddControlMenuItem(menu, control);
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            AddMenuItem(menu, group.IsExpanded ? "CollapseToolGroup" : "ExpandToolGroup", () => group.IsExpanded = !group.IsExpanded);
            var index = panel.Children.IndexOf(group);
            AddMenuItem(menu, "MoveGroupEarlier", () => panel.Reorder(group, (Expander)panel.Children[index - 1], false), index > 0);
            AddMenuItem(menu, "MoveGroupLater", () => panel.Reorder(group, (Expander)panel.Children[index + 1], true), index < panel.Children.Count - 1);
        });
        return group;
    }

    private Button OperationButton(string key, Color color, Action action)
    {
        var button = B(key, action);
        button.Foreground = new SolidColorBrush(color);
        return button;
    }

    private Button CompactButton(string key, string caption, Action action)
    {
        var button = B(key, action);
        button.Content = T(caption);
        return button;
    }
}
