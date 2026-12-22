using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    // At launch use the immutable attempt's requirements, including its original engine set.
    private bool PrepareClipComponents(SongClipAttempt attempt) =>
        SongClipAutomaticPreparation.PrepareIfNeeded(attempt, variant =>
        {
            if (attempt.Settings.Deno?.UltraProfile is not null)
            {
                var cards = SongClipAutomaticPreparation.CardsFor(attempt, variant);
                return Window.GetWindow(this) is { } owner
                    && OfferUltraDownload(owner, cards, attempt.ModelsRoot, attempt.Connections);
            }
            return new SongClipDownloadWindow(Window.GetWindow(this), _l, attempt.ModelsRoot, attempt.Connections,
                variant.Model, variant.Mode, autoDownload: !attempt.ManagedCodecOpsd || SongClipDeno.IsSituational(attempt),
                requestedCards: attempt.NewDirection || attempt.ManagedCodecOpsd ? SongClipAutomaticPreparation.CardsFor(attempt, variant) : null,
                denoAccelerated: SongClipDeno.Accelerated(attempt)).ShowDialog() == true;
        });

    private bool OfferUltraDownload(Window owner, ManagedModelArtifactCard[] cards, string root, int connections,
        SongClipUltraComponents.Damaged? damaged = null)
    {
        if (ApplicationBackgroundOperations.Current is { BlocksNewWork: true } background && !OwnOperation)
        {
            background.ReportBlocked();
            _status.Text = _l("SongClip.OtherOperation");
            return false;
        }
        var files = SongClipVariantCatalog.Files(cards);
        var missing = files
            .Where(item => !File.Exists(item.Path) || new FileInfo(item.Path).Length != item.File.SizeBytes
                || (damaged is not null && item.Card.ModelArtifactId == damaged.Card.ModelArtifactId &&
                    (damaged.File is null || item.File.RelativePath == damaged.File.RelativePath)))
            .Select(item => (item.Card.DisplayName, item.File.RelativePath,
                Bytes: item.File.SizeBytes - SegmentedModelFileDownloader.GetPartialStoredBytes(item.Path, item.File.SizeBytes)))
            .ToArray();
        if (missing.Length == 0) return true;

        var window = SongClipScreenwriterUi.Dialog(owner, SongClipUltra.Title, 650);
        AutomationProperties.SetAutomationId(window, "SongClip.Ultra.DownloadPrompt");
        var panel = new DockPanel { Margin = new(18) };
        var description = _l(damaged is null ? "SongClip.Ultra.DownloadQuestion" : "SongClip.Ultra.Repair");
        var heading = new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture, description, ComponentCardViewModel.FormatBytes(missing.Sum(file => file.Bytes))),
            TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 0, 10)
        };
        DockPanel.SetDock(heading, Dock.Top);
        panel.Children.Add(heading);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 10, 0, 0)
        };
        var decline = PromptDialogUi.Button(_l("SongClip.Ultra.Decline"), () => window.DialogResult = false);
        decline.IsCancel = true;
        AutomationProperties.SetAutomationId(decline, "SongClip.Ultra.Decline");
        buttons.Children.Add(decline);
        var download = PromptDialogUi.Button(_l("SongClip.Download"), () => window.DialogResult = true, primary: true);
        AutomationProperties.SetAutomationId(download, "SongClip.Ultra.Download");
        buttons.Children.Add(download);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);

        var rows = new StackPanel();
        foreach (var group in missing.GroupBy(file => file.DisplayName))
        {
            rows.Children.Add(new TextBlock { Text = group.Key, FontWeight = FontWeights.SemiBold, Margin = new(0, 6, 0, 2) });
            foreach (var file in group)
                rows.Children.Add(new TextBlock
                {
                    Text = file.RelativePath + " · " + ComponentCardViewModel.FormatBytes(file.Bytes),
                    TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 8, 2)
                });
        }
        panel.Children.Add(new ScrollViewer
        {
            Content = rows, MaxHeight = SystemParameters.WorkArea.Height * .5,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        window.Content = panel;
        if (window.ShowDialog() == true)
        {
            // A presence-only audit can otherwise mistake a truncated installation for a valid one.
            foreach (var directory in files
                .Where(item => File.Exists(item.Path) && new FileInfo(item.Path).Length != item.File.SizeBytes)
                .Select(item => item.Card.InstallDirectory).Distinct(StringComparer.OrdinalIgnoreCase))
                ComponentAudit.Invalidate(directory);
            if (new SongClipDownloadWindow(owner, _l, root, connections, autoDownload: true,
                requestedCards: cards, denoAccelerated: true).ShowDialog() == true) return true;
        }

        _ultraVerifiedRoot = null;
        _status.Text = _l(IsUltra ? "SongClip.Ultra.Unavailable" : "SongClip.Ultra.LegacyKept");
        RefreshActions();
        return false;
    }
}
