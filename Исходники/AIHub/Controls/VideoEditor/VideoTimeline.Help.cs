using System.Windows;
using System.Windows.Controls;
using AIHub.Services.VideoEditor;
using Point = System.Windows.Point;

namespace AIHub.Controls.VideoEditor;

internal sealed partial class VideoTimeline
{
    internal Func<string, string> HelpText { get; set; } = key => key;
    internal VideoEnvelopeHandle? UpdateHoverHelp(Point at)
    {
        ToolTipService.SetIsEnabled(this, _pressPoint is null && _envelopeGesture is null);
        if (_pressPoint is not null || _envelopeGesture is not null) return null;
        var block = Blocks().LastOrDefault(b => b.Bounds.Contains(at)); string message;
        var hovered = block is { Item.Subtitle: false } ? block.Item : (VideoItemId?)null;
        if (_hoveredEnvelope != hovered) { _hoveredEnvelope = hovered; InvalidateVisual(); }
        VideoEnvelopeHandle? handle = null;
        if (block is null) {
            var row = (int)((at.Y - Ruler) / Row);
            message = at.Y >= Ruler && row >= 0 && row < Project.Tracks.Count && at.X < Header
                ? HelpText(Project.Tracks[row].Kind == "audio" ? "TrackVolume" : "TrackContext") : HelpText("Timeline");
        }
        else if (block.Item.Subtitle) {
            var n = Project.Narration.Single(n => n.Id == block.Item.Id); message = VideoSeries.Label(Project, n, SeriesText) + "\n" + HelpText("SubtitleClip");
        }
        else {
            var track = Project.Tracks.Single(t => t.Id == block.RowId); var clip = track.Clips.Single(c => c.Id == block.Item.Id);
            var edge = Math.Abs(at.X - block.Bounds.Left) < 8 || Math.Abs(at.X - block.Bounds.Right) < 8;
            handle = track.Locked ? null : EnvelopeHandleAt(block, at);
            var tip = handle switch
            {
                VideoEnvelopeHandle.FadeIn => "FadeInHandle",
                VideoEnvelopeHandle.FadeOut => "FadeOutHandle",
                VideoEnvelopeHandle.Level => track.Kind == "audio" ? "ClipVolumeHandle" : "OpacityHandle",
                _ => edge ? track.Kind == "audio" && Project.StretchAudio ? "StretchEdge" : "TrimEdge" : track.Kind == "audio" ? "AudioClip" : "VideoClip",
            };
            message = VideoSeries.Label(Project, track, clip, SeriesText) + "\n" + HelpText(tip);
        }
        if (ToolTip is System.Windows.Controls.ToolTip { Content: TextBlock text })
            text.Text = message;
        else
        {
            var tooltip = new System.Windows.Controls.ToolTip { PlacementTarget = this };
            tooltip.SetResourceReference(StyleProperty, typeof(System.Windows.Controls.ToolTip));
            var label = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, MaxWidth = 330 };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            tooltip.Content = label;
            ToolTip = tooltip;
        }
        return handle;
    }
}
