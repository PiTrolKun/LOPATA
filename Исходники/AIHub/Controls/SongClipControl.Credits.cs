using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private readonly CheckBox _age18 = new()
    {
        Style = null, Content = "18+", Margin = new(8, 2, 3, 2),
        HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly CheckBox _creditsToggle = new() { Margin = new(0, 0, 3, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _creditsButton = new()
    {
        Padding = new(0, 2, 0, 2), Margin = new(3, 0, 3, 0), BorderThickness = new(0),
        Background = System.Windows.Media.Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Left,
        Cursor = System.Windows.Input.Cursors.Hand
    };

    private void BuildCreditControls(Grid grid)
    {
        var row = new DockPanel();
        Grid.SetRow(row, 1);
        grid.Children.Add(row);
        DockPanel.SetDock(_creditsToggle, Dock.Right);
        row.Children.Add(_creditsToggle);
        row.Children.Add(_creditsButton);
        _creditsButton.SetResourceReference(FontSizeProperty, "UiSmallFontSize");
        _creditsButton.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        _age18.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(_creditsToggle, "SongClip.Credits.Toggle");
        AutomationProperties.SetAutomationId(_creditsButton, "SongClip.Credits.Settings");
        AutomationProperties.SetAutomationId(_age18, "SongClip.Intro.Age18");
        Grid.SetRow(_age18, 1);
        Grid.SetColumn(_age18, 1);
        grid.Children.Add(_age18);
        _creditsButton.Click += (_, _) => OpenCredits();
        _creditsToggle.Checked += (_, _) => ChangeCreditToggle();
        _creditsToggle.Unchecked += (_, _) => ChangeCreditToggle();
        _age18.Checked += (_, _) => ChangeAgeFlag();
        _age18.Unchecked += (_, _) => ChangeAgeFlag();
    }

    private void RefreshCredits()
    {
        string title = _l("SongClip.Credits.Title");
        _creditsButton.Content = new TextBlock { Text = title, TextDecorations = TextDecorations.Underline };
        PromptDialogUi.Label(_creditsButton, _l("SongClip.Credits.Settings"));
        PromptDialogUi.Label(_creditsToggle, title);
        PromptDialogUi.Label(_age18, _l("SongClip.Credits.AgeInfo"));
        _age18.Visibility = IncludeIntro ? Visibility.Visible : Visibility.Collapsed;
        _age18.IsEnabled = !_busy && _project.Song.Length > 0;
        _creditsButton.IsEnabled = !_busy;
        _creditsToggle.IsEnabled = !_busy && !ArtworkRequired;
    }

    private void ChangeAgeFlag()
    {
        bool enabled = _age18.IsChecked == true;
        if (_loading || !IncludeIntro || _busy || enabled == _project.IntroAge18) return;
        _project.IntroAge18 = enabled;
        if (!Checkpoint()) { _project.IntroAge18 = !enabled; _age18.IsChecked = !enabled; return; }
        ReplayArtwork();
    }

    private void ChangeCreditToggle()
    {
        var prior = _project.Credits;
        bool enabled = _creditsToggle.IsChecked == true;
        if (_loading || _busy || ArtworkRequired || enabled == (prior?.Enabled == true)) return;
        _project.Credits = (prior ?? new SongClipCredits()) with { Enabled = enabled };
        if (!Checkpoint()) { _project.Credits = prior; _creditsToggle.IsChecked = !enabled; return; }
        ReplayArtwork();
    }

    private static double? GenerationTimeFor(SongClipProject project, SongClipResult result) =>
        ApplicationBackgroundOperations.Current?.SongClipGenerationSeconds(project.Id, result.Id) ?? result.GenerationSeconds;

    private Task<CreditMetadata> ReadCreditsAsync(SongClipProject project, string? song, string? video,
        SongClipCredits options, string? id, CancellationToken token)
    {
        var result = id == null ? null : project.Results.FirstOrDefault(r => r.Id == id);
        var elapsed = result == null ? null : GenerationTimeFor(project, result);
        return CreditMetadata.ReadAsync(song, video, options.For(id), _l, token, videoGenerationSeconds: elapsed,
            runMode: result == null ? null : SongClipRunMode.From(result));
    }

    internal async Task<bool> OpenLightProCreditsAsync(SongClipProject project)
    {
        if (Window.GetWindow(this) is not { } owner) return false;
        var settings = project.Credits ?? new();
        var song = project.Song.Length == 0 ? null : _store.Resolve(project.Id, project.Song);
        var metadata = await CreditMetadata.ReadAsync(song, null, settings.For(null), _l,
            ApplicationBackgroundOperations.ExitToken, runMode: SongClipRunMode.LightPro, planned: true);
        if (!owner.IsVisible) return false;
        var window = new SongClipCreditsWindow(owner, _l, settings, null, metadata);
        if (window.ShowDialog() != true || window.Value is not { } updated) return false;
        project.IntroEnabled = true;
        project.Credits = updated with { Enabled = true };
        return true;
    }

    private async void OpenCredits()
    {
        if (_busy || Window.GetWindow(this) is not { } owner) return;
        var project = _project;
        var result = SelectedResult();
        var intermediate = result == null ? FindUnimprovedClip() : null;
        string? id = result?.Id ?? (intermediate != null ? project.PendingAttemptId : null);
        var before = project.Credits;
        var settings = before ?? new();
        _creditsButton.IsEnabled = false;
        ReleaseWorkspacePreview();
        try
        {
            string? song = project.Song.Length > 0 ? _store.Resolve(project.Id, project.Song) : null;
            var input = result == null ? intermediate?.File : _store.Resolve(project.Id, result.File);
            var metadata = await ReadCreditsAsync(project, song, input, settings, id, ApplicationBackgroundOperations.ExitToken);
            if (_busy || !IsVisible || !ReferenceEquals(_project, project) || project.Credits != before || SelectedResult()?.Id != result?.Id) return;
            var window = new SongClipCreditsWindow(owner, _l, settings, id, metadata);
            if (window.ShowDialog() != true || window.Value is not { } updated || !ReferenceEquals(_project, project)) return;
            project.Credits = updated;
            if (!Checkpoint()) project.Credits = before;
            else if (updated.Enabled || ArtworkRequired) ReplayArtwork();
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { _status.Text = IntroError("SongClip.Intro.PreviewFailed", error); }
        finally { RefreshCredits(); }
    }
}
