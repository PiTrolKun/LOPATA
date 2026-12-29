using AIHub.Services.VoiceNotifications;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Brushes = System.Windows.Media.Brushes;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private Uri? _selectedPreviewSource;
    private Window? _expandedPreviewWindow;
    private MediaElement? _expandedPreviewMedia;

    private void ShowResult()
    {
        if (!_observing && _review >= 0)
        {
            _review = -1;
            RestorePlayer();
            RefreshStrip(true);
        }
        ReleaseWorkspacePreview();
        LoadIntroSetting();
        RefreshIntroToggle();
        _selectedPreviewSource = SelectedResult() is { } result
            ? new Uri(_store.Resolve(_project.Id, result.File)) : null;
    }

    private void TogglePreviewPlayback()
    {
        if (_previewParts?.Waiting != null || PreviewSource == null)
        {
            if (_introPreparation != null) ReleaseWorkspacePreview();
            else if (_introRequested) _ = PrepareIntroPreviewAsync();
            return;
        }
        CloseExpandedPreview();
        if (PreviewSource is not { } source) return;
        if (_playing)
        {
            _preview.IsMuted = true;
            VoiceMediaElement.Pause(_preview);
            _playing = false;
            return;
        }

        PlayPreview(source);
    }

    private void PlayPreview(Uri source)
    {
        StartPart(_preview, source);
    }

    private void StartPart(MediaElement media, Uri source)
    {
        if (media.Source != source) media.Source = source;
        media.IsMuted = false;
        VoiceMediaElement.Play(media);
        // Run after the notification service has retired the old playback.
        media.MediaEnded -= PreviewEnded;
        media.MediaEnded += PreviewEnded;
        if (media == _preview) _playing = true;
    }

    private void PreviewEnded(object sender, RoutedEventArgs args)
    {
        if (sender is not MediaElement media || media.Source == null || media.Source != PreviewSource ||
            media != _preview && media != _expandedPreviewMedia) return;
        media.IsMuted = true;
        VoiceMediaElement.Pause(media);
        if (media == _preview) _playing = false;
        AdvancePreview(media);
    }

    private void AdvancePreview(MediaElement media)
    {
        if (_previewParts is { } parts)
        {
            parts.Waiting = null;
            if (parts.Advance())
            {
                StartPart(media, parts.Current!);
                return;
            }
            if (_introPreparation != null)
            {
                // A short clip can end before the credits finish. Keep the last frame muted.
                parts.Waiting = media;
                return;
            }
            parts.Rewind();
        }
        if (media.Source != PreviewSource) ReleasePreviewMedia(media);
        else media.Position = TimeSpan.Zero;
    }

    private void OpenExpandedPreview()
    {
        if (_expandedPreviewWindow is { } existing)
        {
            existing.Activate();
            return;
        }
        if (_previewParts?.Waiting != null) return;
        if (PreviewSource is not { } source)
        {
            if (_introRequested) _ = PrepareIntroPreviewAsync(expanded: true);
            return;
        }

        var position = _preview.Source == source ? _preview.Position : TimeSpan.Zero;
        ReleasePreviewMedia(_preview);
        _playing = false;
        var media = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            Stretch = Stretch.Uniform
        };
        var window = new Window
        {
            Owner = Window.GetWindow(this),
            Content = media,
            WindowState = WindowState.Maximized,
            Background = Brushes.Black
        };
        AutomationProperties.SetAutomationId(media, "SongClip.Player.Media");
        AutomationProperties.SetAutomationId(window, "SongClip.Player.Window");
        _expandedPreviewMedia = media;
        _expandedPreviewWindow = window;
        media.MediaFailed += (_, _) => OnPreviewMediaFailed(media);
        if (position > TimeSpan.Zero) media.MediaOpened += ResumePosition;
        void ResumePosition(object? sender, RoutedEventArgs args)
        {
            media.MediaOpened -= ResumePosition;
            if (media == _expandedPreviewMedia && media.Source == source) media.Position = position;
        }
        // Closing runs before the native window is destroyed. The Manual mode permits
        // transport commands; automatic Play/Close previously made Stop throw here.
        window.Closing += (_, _) => ReleasePreviewMedia(media);
        window.Closed += (_, _) =>
        {
            // Closing can be skipped for owned windows when their owner closes.
            ReleasePreviewMedia(media);
            if (ReferenceEquals(_expandedPreviewWindow, window))
            {
                _expandedPreviewWindow = null;
                _expandedPreviewMedia = null;
                _previewParts?.Rewind();
            }
            window.Content = null;
        };
        window.Show();
        // Queue the native open only if this player still owns the selected result.
        // Closing in the same dispatcher turn must never start a decoder.
        _ = window.Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(_expandedPreviewWindow, window) ||
                !ReferenceEquals(_expandedPreviewMedia, media) ||
                !window.IsVisible || !ReferenceEquals(window.Content, media) || PreviewSource != source)
                return;
            StartPart(media, source);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void CloseExpandedPreview()
    {
        if (_expandedPreviewMedia is { } media) media.IsMuted = true;
        _expandedPreviewWindow?.Close();
    }

    private void SuspendPreview()
    {
        CloseExpandedPreview();
        ReleasePreviewMedia(_preview);
        _playing = false;
    }

    private static void ReleasePreviewMedia(MediaElement media)
    {
        // WPF queues native media operations. Mute first so pending open/play callbacks
        // cannot produce a short sound while Stop/Close and URI removal are processed.
        media.IsMuted = true;
        VoiceMediaElement.Stop(media);
        VoiceMediaElement.Close(media);
        media.Source = null;
    }
}
