using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Models;
using AIHub.Services.MusicScore;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls;

internal sealed class MusicFtwIntroWindow : Window
{
    private readonly MusicFtwIntroReview _review;
    private readonly Func<string, string> _localize;
    private readonly MediaPlayer _player = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DirectoryInfo _preview = Directory.CreateTempSubdirectory("LOPATA-intro-preview-");
    private readonly TextBlock _status = MusicAudioUi.Text();
    private bool _rendering;

    internal MusicFtwIntroWindow(MusicFtwIntroReview review, Func<string, string> localize, bool alreadyApplied)
    {
        _review = review;
        _localize = localize;
        var title = Local("Title");
        MusicWishUi.PrepareWindow(this, title, "Music.Ftw.Intro", 620);
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var columns = new StackPanel { Margin = new(18) };
        Content = columns;
        var summary = MusicAudioUi.Text();
        summary.TextWrapping = TextWrapping.Wrap;
        summary.Margin = new(0, 0, 0, 12);
        summary.Text = review.Filled == 0 ? Local("Clear") : string.Format(Local("Found"), review.Filled);
        columns.Children.Add(summary);
        var previews = new WrapPanel();
        columns.Children.Add(previews);
        previews.Children.Add(CreateButton("Original", async () => await PlayAsync(_review.OriginalSheet, "original")));
        if (review.ProposalSheet is { } alternative)
            previews.Children.Add(CreateButton("Proposal", async () => await PlayAsync(alternative, "proposal")));
        previews.Children.Add(CreateButton("Stop", () => { _player.Stop(); return Task.CompletedTask; }));
        var info = MusicAudioUi.Text();
        info.Text = Local("PreviewHint");
        info.TextWrapping = TextWrapping.Wrap;
        info.Margin = new(0, 8, 0, 0);
        columns.Children.Add(info);
        _status.TextWrapping = TextWrapping.Wrap;
        columns.Children.Add(_status);

        var footer = new WrapPanel { Margin = new(0, 16, 0, 0), HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        columns.Children.Add(footer);
        if (alreadyApplied)
            footer.Children.Add(CreateButton("UseOriginal", () => { UseOriginal = true; DialogResult = true; return Task.CompletedTask; }));
        if (!alreadyApplied && review.Proposal is not null)
            footer.Children.Add(CreateButton("Apply", () => { DialogResult = true; return Task.CompletedTask; }));
        var cancel = new Button { Content = localize("Common.Close"), IsCancel = true, Padding = new(9, 4, 9, 4) };
        footer.Children.Add(cancel);
        Closed += (_, _) =>
        {
            _lifetime.Cancel();
            _player.Close();
            if (!_rendering) CleanPreview();
            _lifetime.Dispose();
        };
        _player.MediaFailed += (_, _) => _status.Text = Local("PreviewFailed");
    }

    internal bool UseOriginal { get; private set; }

    private string Local(string part) => _localize("Music.Ftw.Intro." + part);

    private Button CreateButton(string label, Func<Task> command)
    {
        var button = new Button { Content = Local(label), Padding = new(9, 4, 9, 4), Margin = new(0, 0, 8, 4) };
        AutomationProperties.SetAutomationId(button, "Music.Ftw.Intro." + label);
        button.Click += async (_, _) =>
        {
            try { await command(); }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            { _status.Text = Local("PreviewFailed"); }
        };
        return button;
    }

    private async Task PlayAsync(MusicScoreSheet sheet, string name)
    {
        if (_rendering) return;
        _rendering = true;
        var token = _lifetime.Token;
        try
        {
            _player.Close();
            var path = Path.Combine(_preview.FullName, name + ".wav");
            if (!File.Exists(path))
                await Task.Run(() => MusicScorePreview.Write(path, sheet with { Seconds = Math.Min(40, sheet.Seconds) }, token), token);
            token.ThrowIfCancellationRequested();
            _status.Text = "";
            _player.Open(new Uri(path));
            _player.Play();
        }
        finally
        {
            _rendering = false;
            if (token.IsCancellationRequested) CleanPreview();
        }
    }

    private void CleanPreview()
    {
        try
        {
            foreach (var name in new[] { "original.wav", "proposal.wav" })
                File.Delete(Path.Combine(_preview.FullName, name));
            _preview.Delete();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { AIHub.Services.OwnedProcessRegistry.Log("music_intro_preview_cleanup_failed", "Music.Ftw.Intro", detail: ex.GetType().Name); }
    }
}
