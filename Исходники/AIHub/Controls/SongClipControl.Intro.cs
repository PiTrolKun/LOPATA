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
    private PreviewParts? _previewParts;
    private CancellationTokenSource? _introPreparation;
    private bool _introRequested;
    private string? _preparingArtwork;

    private Uri? PreviewSource => _introRequested ? _previewParts?.Current : _selectedPreviewSource;
    private bool ArtworkRequired => SelectedResult()?.LightPro == true;
    private bool IncludeIntro => ArtworkRequired || _project.IntroEnabled;
    private bool HasSelectedArtwork => ArtworkRequired || _project.HasArtwork;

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
        _introToggle.IsEnabled = !_busy && _project.Song.Length > 0 && !ArtworkRequired;
        RefreshCredits();
    }

    private void LoadIntroSetting()
    {
        _introToggle.IsChecked = IncludeIntro;
        _age18.IsChecked = _project.IntroAge18;
        _creditsToggle.IsChecked = ArtworkRequired || _project.Credits?.Enabled == true;
        _introRequested = HasSelectedArtwork;
    }

    private void ToggleIntro()
    {
        bool enabled = _introToggle.IsChecked == true;
        if (_loading || ArtworkRequired || !_introToggle.IsEnabled || _project.IntroEnabled == enabled) return;
        _project.IntroEnabled = enabled;
        if (!Checkpoint())
        {
            _project.IntroEnabled = !enabled;
            _introToggle.IsChecked = !enabled;
            return;
        }

        ReplayArtwork();
    }

    private void ReplayArtwork()
    {
        RefreshCredits();
        ReleaseWorkspacePreview();
        _introRequested = HasSelectedArtwork;
        if (_introRequested) _ = PrepareIntroPreviewAsync();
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
        _previewParts?.Dispose();
        _previewParts = null;
    }

    private void ClearIntroPreparingStatus()
    {
        if (_status.Text == _preparingArtwork) _status.Text = "";
        _preparingArtwork = null;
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
