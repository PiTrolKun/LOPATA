using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private readonly CheckBox _introToggle = new() { Margin = new(3, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _introLabel = new() { TextWrapping = TextWrapping.NoWrap };
    private SongClipIntro.Preview? _introPreview;
    private CancellationTokenSource? _introPreparation;
    private bool _introRequested;

    private Uri? PreviewSource => _introRequested
        ? _introPreview is { } preview ? new Uri(preview.File) : null
        : _selectedPreviewSource;

    private CheckBox BuildIntroToggle()
    {
        _introToggle.Content = _introLabel;
        _introToggle.SetResourceReference(FontSizeProperty, "UiSmallFontSize");
        AutomationProperties.SetAutomationId(_introToggle, "SongClip.Intro.Toggle");
        _introToggle.Checked += (_, _) => ToggleIntro();
        _introToggle.Unchecked += (_, _) => ToggleIntro();
        return _introToggle;
    }

    private void RefreshIntroToggle()
    {
        var title = _l("SongClip.Intro.Toggle");
        _introLabel.Text = title;
        _introToggle.ToolTip = title;
        AutomationProperties.SetName(_introToggle, title);
        _introToggle.IsEnabled = !_busy && _project.Song.Length > 0;
    }

    private void LoadIntroSetting()
    {
        _introToggle.IsChecked = _project.IntroEnabled;
        _introRequested = _project.IntroEnabled && _selectedPreviewSource is null;
    }

    private void ToggleIntro()
    {
        bool enabled = _introToggle.IsChecked == true;
        if (_loading || !_introToggle.IsEnabled || _project.IntroEnabled == enabled) return;
        _project.IntroEnabled = enabled;
        if (!Checkpoint())
        {
            _project.IntroEnabled = !enabled;
            _introToggle.IsChecked = !enabled;
            return;
        }

        ReleaseWorkspacePreview();
        _introRequested = enabled;
        if (enabled) _ = PrepareIntroPreviewAsync();
    }

    private async Task PrepareIntroPreviewAsync()
    {
        if (_busy || !IsVisible || !_introRequested || _introPreparation is not null || _project.Song.Length == 0) return;
        var project = _project;
        using var preparation = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _introPreparation = preparation;
        _status.Text = _l("SongClip.Intro.Preparing");
        try
        {
            var song = _store.Resolve(project.Id, project.Song);
            var size = OutputSize;
            var preview = await SongClipIntro.PreviewAsync(song, IntroSongTitle(project, song), size.Width, size.Height, preparation.Token);
            if (!ReferenceEquals(_introPreparation, preparation) || preparation.IsCancellationRequested ||
                !ReferenceEquals(_project, project) || _busy || !IsVisible)
            {
                preview.Dispose();
                return;
            }

            _introPreview = preview;
            PlayPreview(new Uri(preview.File));
        }
        catch (OperationCanceledException) when (preparation.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (ReferenceEquals(_introPreparation, preparation))
            {
                ReleaseWorkspacePreview();
                _status.Text = IntroError("SongClip.Intro.PreviewFailed", error);
            }
        }
        finally
        {
            if (ReferenceEquals(_introPreparation, preparation))
            {
                _introPreparation = null;
                ClearIntroPreparingStatus();
            }
        }
    }

    private void OnIntroMediaFailed()
    {
        if (_introPreview is null || _preview.Source != PreviewSource) return;
        ReleaseWorkspacePreview();
        _status.Text = _l("SongClip.Intro.PlaybackFailed");
    }

    private void ReleaseWorkspacePreview()
    {
        SuspendPreview();
        DiscardIntroPreview();
    }

    private void DiscardIntroPreview()
    {
        var pending = _introPreparation;
        _introPreparation = null;
        if (pending is not null)
        {
            pending.Cancel();
            ClearIntroPreparingStatus();
        }
        _introPreview?.Dispose();
        _introPreview = null;
    }

    private void ClearIntroPreparingStatus()
    {
        if (_status.Text == _l("SongClip.Intro.Preparing")) _status.Text = "";
    }

    private static string IntroSongTitle(SongClipProject project, string song)
    {
        if (!string.IsNullOrWhiteSpace(project.SongFileName)) return Path.GetFileNameWithoutExtension(project.SongFileName);
        if (project.Song.StartsWith("attachments/", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(project.Name))
            return project.Name;
        return Path.GetFileNameWithoutExtension(song);
    }

    private string IntroError(string key, Exception error)
    {
        OwnedProcessRegistry.Log("song_clip_intro_failed", "SongClip", detail: error.Message);
        string reason = error.Message.StartsWith("VideoEditor.", StringComparison.Ordinal)
            ? _l(error.Message.Split(':')[0])
            : FormatEngineFailure(error);
        return string.Format(_l(key), reason);
    }
}
