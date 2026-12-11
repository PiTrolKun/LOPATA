using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services.SongClip;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private sealed class PreviewSlot
    {
        private SongClipPreviewFrame? _pending;

        internal void Publish(SongClipPreviewFrame frame) => Interlocked.Exchange(ref _pending, frame);
        internal SongClipPreviewFrame? Take() => Interlocked.Exchange(ref _pending, null);
    }

    private readonly System.Windows.Controls.Image _livePreviewImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _livePreviewCaption = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
    private StackPanel _previewPlaybackControls = null!;
    private Grid _livePreviewSurface = null!;
    private PreviewSlot? _livePreview;

    private Grid BuildLivePreviewSurface()
    {
        var preview = new Grid { ClipToBounds = true };
        preview.Children.Add(_preview);
        _livePreviewSurface = new Grid { Background = Brushes.Black, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(_livePreviewImage, "SongClip.LivePreview");
        AutomationProperties.SetAutomationId(_livePreviewCaption, "SongClip.LivePreview.Caption");
        RenderOptions.SetBitmapScalingMode(_livePreviewImage, BitmapScalingMode.Linear);
        _livePreviewSurface.Children.Add(_livePreviewImage);
        _livePreviewSurface.Children.Add(new Border
        {
            Child = _livePreviewCaption, Padding = new(10, 5, 10, 5),
            Background = new SolidColorBrush(Color.FromArgb(204, 0, 0, 0)),
            HorizontalAlignment = System.Windows.HorizontalAlignment.Left, VerticalAlignment = System.Windows.VerticalAlignment.Bottom
        });
        preview.Children.Add(_livePreviewSurface);
        return preview;
    }

    private Action<SongClipPreviewFrame> BeginLivePreview(bool deno)
    {
        if (deno || _introRequested) SuspendPreviewPlayback();
        DiscardIntroPreview();
        _introRequested = false;
        var slot = _livePreview = new();
        return slot.Publish;
    }

    private void FlushLivePreview()
    {
        if (!IsVisible || _livePreview?.Take() is not { } frame) return;
        if (_previewPlaybackControls.IsEnabled) SuspendPreviewPlayback();
        _livePreviewImage.Source = frame.Image;
        var caption = frame.Kind switch
        {
            SongClipPreviewKind.Deno => "SongClip.DenoPreviewFrame",
            SongClipPreviewKind.Background => "SongClip.PreviewBackground",
            SongClipPreviewKind.Card => "SongClip.PreviewCard",
            SongClipPreviewKind.Transition => "SongClip.PreviewTransition",
            _ => "SongClip.PreviewScene"
        };
        _livePreviewCaption.Text = string.Format(CultureInfo.CurrentCulture, _l(caption),
            frame.Scene, frame.Pass, frame.Step, frame.Steps);
        _livePreviewSurface.Visibility = Visibility.Visible;
    }

    private void SuspendPreviewPlayback()
    {
        SuspendPreview();
        _previewPlaybackControls.IsEnabled = false;
    }

    private void EndLivePreview()
    {
        _livePreview = null;
        _livePreviewSurface.Visibility = Visibility.Collapsed;
        _livePreviewImage.Source = null;
        _livePreviewCaption.Text = "";
        _previewPlaybackControls.IsEnabled = true;
    }
}
