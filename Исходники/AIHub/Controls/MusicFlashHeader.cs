using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using AIHub.Services;

namespace AIHub.Controls;

/// <summary>Keep the attribution visible for Flash generation and playback.</summary>
internal sealed class MusicFlashHeader : WrapPanel
{
    private readonly MusicWorkspaceControl _workspace;
    private readonly TextBlock _ruach;
    private Func<string, string> _l = key => key;

    internal MusicFlashHeader(MusicWorkspaceControl workspace)
    {
        _workspace = workspace;
        Margin = new(8, 0, 8, 4);
        Children.Add(Credit("ACE Music", "https://acemusic.ai", "Music.Flash.Attribution"));
        _ruach = Credit("Ruach Studio", "https://github.com/igrbible/Ruach_Studio", "Music.Hybrid.Ruach");
        _ruach.Margin = new(12, 0, 0, 0);
        _ruach.ToolTip = MusicFtwCatalog.Attribution;
        Children.Add(_ruach);
    }

    private TextBlock Credit(string name, string url, string id)
    {
        var credit = MusicAudioUi.Text(16);
        var link = new Hyperlink(new Run(name)) { NavigateUri = new Uri(url) };
        link.SetResourceReference(TextElement.ForegroundProperty, "TextPrimaryBrush");
        link.RequestNavigate += (_, args) => {
            args.Handled = true;
            try { using var browser = Process.Start(new ProcessStartInfo(args.Uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            { _workspace.Status.AppendLog(string.Format(_l("Music.Models.Hybrid.LinkFailed"), url)); }
        };
        credit.Inlines.Add(link);
        AutomationProperties.SetAutomationId(credit, id);
        return credit;
    }

    internal void Localize(Func<string, string> localize)
    {
        _l = localize;
        Refresh();
    }

    internal void Refresh()
    {
        var current = _workspace.Generation.Variation;
        var playing = _workspace.Player.CurrentTrack?.JobId is { } id
            ? _workspace.Projects.Current.Steps.FirstOrDefault(step => step.JobId == id)?.Snapshot.Variation : null;
        var hybrid = MusicHybridCatalog.IsHybrid(current) || MusicHybridCatalog.IsHybrid(playing);
        _ruach.Visibility = hybrid ? Visibility.Visible : Visibility.Collapsed;
        Visibility = hybrid || MusicFlashCatalog.IsFlash(current) || playing == MusicFlashCatalog.Variation
            ? Visibility.Visible : Visibility.Collapsed;
    }
}
