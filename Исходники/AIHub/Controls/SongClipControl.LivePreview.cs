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
    private readonly System.Windows.Controls.Image _livePreviewImage = new() { Stretch = Stretch.Uniform };
    private readonly TextBlock _livePreviewCaption = new() { Foreground = Brushes.White, TextWrapping = TextWrapping.Wrap };
    private StackPanel _previewPlaybackControls = null!;
    private Grid _livePreviewSurface = null!;
    private readonly SongClipFrameHistory _frames = new();
    private readonly SongClipTimingView _timingView = new();
    private SongClipFrameStrip _strip = null!;
    private System.Windows.Controls.Button _detach = null!, _returnLive = null!;
    private SongClipWatchWindow? _watch;
    private SongClipObservationTiming? _timeline;
    private SongClipTimingHighlight _now = SongClipTimingHighlight.Empty;
    private ImageSource? _currentImage;
    private int _received, _review = -1;
    private bool _observing;
    private string _watchState = "";

    private Grid BuildTimingSurface()
    {
        var grid = new Grid();
        grid.Children.Add(_timings);
        grid.Children.Add(_timingView);
        _timingView.Scrolled = UpdateStrip;
        AutomationProperties.SetName(_timingView, _l("SongClip.Timings"));
        return grid;
    }

    private SongClipFrameStrip BuildStrip() =>
        _strip = new SongClipFrameStrip(_frames, _l, FrameCaption, SelectFrame, FollowFrames, UpdateStrip);

    private void UpdateStrip() => RefreshStrip(false);

    private void RefreshStrip(bool follow)
    {
        var back = _l(_observing ? "SongClip.Watch.Follow" :
            SelectedResult() is null ? "SongClip.Watch.Exit" : "SongClip.Watch.Clip");
        _strip.Update(_received, _review, _timingView.Manual, !_observing, back, follow);
        RefreshInspectionFrames();
        _returnLive.Content = back;
        AutomationProperties.SetName(_returnLive, back);
        _returnLive.Visibility = _strip.CanReturn ? Visibility.Visible : Visibility.Collapsed;
    }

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
        _detach = Button("Watch.Open", () => OpenWatch(null), "Watch.Open");
        _detach.ToolTip = _detach.Content;
        _detach.Content = "↗";
        _detach.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        _detach.VerticalAlignment = VerticalAlignment.Top;
        _detach.MinWidth = 0;
        _detach.Width = 36;
        _detach.Padding = new(0);
        _detach.Visibility = Visibility.Collapsed;
        preview.Children.Add(_detach);
        _returnLive = Button("Watch.Follow", FollowFrames, "Watch.Follow");
        _returnLive.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        _returnLive.VerticalAlignment = VerticalAlignment.Top;
        _returnLive.Visibility = Visibility.Collapsed;
        _returnLive.Padding = new(6, 2, 6, 2);
        preview.Children.Add(_returnLive);
        return preview;
    }

    private Action<SongClipPreviewFrame> BeginLivePreview(SongClipAttempt attempt)
    {
        if (SongClipModes.IsDeno(attempt) || _introRequested) SuspendPreviewPlayback();
        DiscardIntroPreview();
        _introRequested = false;
        _observing = true;
        var publish = _frames.Begin(attempt.ProjectId, attempt.Id);
        _timeline = new(attempt);
        _timingView.Reset(_timeline.Rows);
        _review = -1;
        _received = 0;
        _currentImage = null;
        _now = SongClipTimingHighlight.Empty;
        _watchState = _l("SongClip.Watch.Waiting");
        _detach.Visibility = Visibility.Visible;
        _watch?.Present(null, "", "");
        _watch?.SetStatus(0, _watchState);
        RefreshStrip(true);
        FlushLivePreview();
        return publish;
    }

    private void FlushLivePreview()
    {
        if (!_observing) return;
        var count = _frames.Count;
        if (count <= _received) return;
        var frame = _frames[count - 1];
        var changed = _received == 0 || _frames[_received - 1].Slot != frame.Slot;
        _received = count;
        _currentImage = frame.Image;
        if (changed) _now = _timeline?.At(frame.Slot) ?? SongClipTimingHighlight.Empty;
        if (_review < 0) DisplayFrame(frame, _currentImage, _now, changed);
        _watch?.Present(_currentImage, WatchCaption(frame), _now.Lyrics);
        UpdateWatchStatus();
        UpdateStrip();
    }

    private void DisplayFrame(SongClipPreviewFrame frame, ImageSource image, SongClipTimingHighlight highlight,
        bool changed, bool jump = false, bool follow = false)
    {
        if (_previewPlaybackControls.IsEnabled) SuspendPreviewPlayback();
        _livePreviewImage.Source = image;
        _livePreviewCaption.Text = FrameCaption(frame);
        _livePreviewSurface.Visibility = Visibility.Visible;
        if (changed && _timeline is not null && _timeline.Rows.Length > 0 && _timeline.HasCues)
        {
            _timings.Visibility = Visibility.Collapsed;
            _timingView.Visibility = Visibility.Visible;
            _timingView.Show(highlight, jump, follow);
        }
    }

    private string WatchCaption(SongClipPreviewFrame frame) =>
        frame.Kind is SongClipPreviewKind.Scene or SongClipPreviewKind.Deno
            ? string.Format(CultureInfo.CurrentCulture, _l("SongClip.Watch.Step"), frame.Scene, frame.Pass, frame.Step, frame.Steps)
            : FrameCaption(frame);

    private string FrameCaption(SongClipPreviewFrame frame)
    {
        var caption = frame.Kind switch
        {
            SongClipPreviewKind.Deno => "SongClip.DenoPreviewFrame",
            SongClipPreviewKind.Background => "SongClip.PreviewBackground",
            SongClipPreviewKind.Card => "SongClip.PreviewCard",
            SongClipPreviewKind.Transition => "SongClip.PreviewTransition",
            _ => "SongClip.PreviewScene"
        };
        var text = string.Format(CultureInfo.CurrentCulture, _l(caption), frame.Scene, frame.Pass, frame.Step, frame.Steps);
        return frame.Revision == 1 ? text : text + " · " +
            string.Format(CultureInfo.CurrentCulture, _l("SongClip.Watch.Revision"), frame.Revision);
    }

    private void SelectFrame(int index)
    {
        if (index < 0 || index >= _received || _frames.ProjectId != _project.Id) return;
        if (!_observing) ReleaseWorkspacePreview();
        var frame = _frames[index];
        _review = index;
        DisplayFrame(frame, frame.Image, _timeline?.At(frame.Slot) ?? SongClipTimingHighlight.Empty, true, jump: true);
        UpdateStrip();
    }

    private void FollowFrames()
    {
        _review = -1;
        FlushLivePreview();
        if (_observing && _currentImage is not null)
            DisplayFrame(_frames[_received - 1], _currentImage, _now, true, follow: true);
        else if (!_observing)
        {
            RestorePlayer();
            ShowResult();
        }
        RefreshStrip(true);
    }

    private void OpenWatch(string? placementPath)
    {
        if (!_observing) return;
        if (_watch is { } existing)
        {
            if (existing.WindowState == WindowState.Minimized) existing.WindowState = WindowState.Normal;
            existing.Activate();
            return;
        }
        if (Window.GetWindow(this) is not { } host) return;
        host.Closed += HostClosed;
        var watch = _watch = new SongClipWatchWindow(_l, () =>
        {
            if (host is MainWindow main) main.ReturnToSongClip();
            else
            {
                if (!host.IsVisible) host.Show();
                if (host.WindowState == WindowState.Minimized) host.WindowState = WindowState.Normal;
                host.Activate();
            }
            FollowFrames();
        }, placementPath);
        watch.Closed += (_, _) =>
        {
            host.Closed -= HostClosed;
            _watch = null;
        };
        watch.Present(_currentImage, _received == 0 ? "" : WatchCaption(_frames[_received - 1]), _now.Lyrics);
        UpdateWatchStatus();
        watch.Show();
    }

    private void HostClosed(object? sender, EventArgs e)
    {
        _frames.Clear();
        _timeline = null;
        HideObservation();
    }

    private void UpdateWatchStatus()
    {
        if (_watch is null) return;
        var state = !_observing || _received == 0 ? _watchState : _stage;
        _watch.SetStatus(_fraction, $"{_fraction:P0} · {state}");
    }

    private void SuspendPreviewPlayback()
    {
        SuspendPreview();
        _previewPlaybackControls.IsEnabled = false;
    }

    private void RestorePlayer()
    {
        _livePreviewSurface.Visibility = Visibility.Collapsed;
        _livePreviewImage.Source = null;
        _livePreviewCaption.Text = "";
        _previewPlaybackControls.IsEnabled = true;
        _timings.Visibility = Visibility.Visible;
        _timingView.Visibility = Visibility.Collapsed;
        _timingView.ResumeFollowing();
    }

    private void EndLivePreview(string state)
    {
        if (!_observing) return;
        _frames.End();
        FlushLivePreview();
        _observing = false;
        _watchState = _l("SongClip.Watch." + state);
        _detach.Visibility = Visibility.Collapsed;
        _review = -1;
        RestorePlayer();
        UpdateStrip();
        UpdateWatchStatus();
    }

    private void ShowProjectObservation()
    {
        // Keep only the most recent attempt. Visiting another draft must not
        // discard the frames of a paused attempt or show them on the wrong page.
        if (_frames.ProjectId is null) return;
        if (_frames.ProjectId != _project.Id)
        {
            HideObservation();
            return;
        }
        if (_received == 0 && _frames.Count > 0 && _timeline is not null)
        {
            _received = _frames.Count;
            _timingView.Reset(_timeline.Rows);
            RefreshStrip(true);
        }
    }

    private void HideObservation()
    {
        _watch?.Close();
        _observing = false;
        _frames.End();
        _review = -1;
        _received = 0;
        _currentImage = null;
        _now = SongClipTimingHighlight.Empty;
        _timingView.Reset([]);
        _detach.Visibility = Visibility.Collapsed;
        RestorePlayer();
        RefreshStrip(true);
    }
}
