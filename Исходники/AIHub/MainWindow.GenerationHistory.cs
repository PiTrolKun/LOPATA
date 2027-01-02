using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Threading;
using AIHub.Models;
using AIHub.Services;
using WpfControls = System.Windows.Controls;

namespace AIHub;

public partial class MainWindow
{
    private Window? _generationHistoryWindow;

    private async void GenerationHistoryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_generationHistoryWindow is { } opened) { opened.Activate(); return; }
        if (_backgroundOperations is not { } controller) return;

        var window = new Window
        {
            Owner = this, Title = L("GenerationHistory.Title"), Width = 1000, Height = 530,
            MinWidth = 490, MinHeight = 260, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.Resources.MergedDictionaries.Add(Resources);
        window.SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        window.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var list = new WpfControls.ListBox { Margin = new(12), HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch };
        list.SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        list.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(list, "GenerationHistory.Entries");
        window.Content = list;
        var clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        var records = new Dictionary<string, BackgroundOperationState>(StringComparer.Ordinal);
        var rows = new Dictionary<string, (WpfControls.ListBoxItem Item, WpfControls.TextBlock Label, WpfControls.TextBlock Icon, WpfControls.Button Resume)>(StringComparer.Ordinal);
        list.MouseDoubleClick += (_, _) => OpenResult();
        list.KeyDown += (_, args) => { if (args.Key == Key.Enter) { OpenResult(); args.Handled = true; } };
        window.Closed += (_, _) => { clock.Stop(); _generationHistoryWindow = null; };
        _generationHistoryWindow = window;
        window.Show();
        try
        {
            foreach (var state in await Task.Run(controller.LoadGenerationHistory)) records[state.Id] = state;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            list.Items.Add(L("GenerationHistory.Unavailable"));
        }
        if (_generationHistoryWindow != window) return;
        clock.Tick += (_, _) => Refresh();
        Refresh(); clock.Start();

        void OpenResult()
        {
            if (list.SelectedItem is not WpfControls.ListBoxItem { Tag: string id } || !records.TryGetValue(id, out var state)
                || state.Phase != BackgroundOperationPhase.Completed || state.GenerationHistory is not { } history) return;
            var available = history.OutputPaths.Where(File.Exists).ToArray();
            if (state.Kind == Services.VideoRepair.VideoRepairSession.Kind && available.Length == 1)
            {
                _ = OpenRepairFromHistoryAsync(window, available[0]);
                return;
            }
            if (available.Length == 1) Open(available[0]);
            else if (available.Length > 1)
            {
                var menu = new WpfControls.ContextMenu { PlacementTarget = list };
                foreach (var path in available)
                {
                    var item = new WpfControls.MenuItem { Header = Path.GetFileName(path) };
                    item.Click += (_, _) => Open(path);
                    menu.Items.Add(item);
                }
                menu.IsOpen = true;
            }
        }

        void Open(string path) => _fileViewerService.Open(window, path, _appSettings.FileViewer, _isDarkTheme, _localizationService);

        async Task ResumeAsync(string id)
        {
            if (controller.StoppedOperations.All(state => state.Id != id)) return;
            if (_storageConfigurationError is not null) { StatusText.Text = SetupConfigurationMessage(); return; }
            if (controller.BlocksNewWork) { controller.ReportBlocked(); return; }
            window.Close();
            try { await controller.ResumeAsync(id, _backgroundLifetime.Token); }
            catch (OperationCanceledException) { }
            catch (Exception error) { ReportBackgroundFailure(error); }
            finally { RefreshBackgroundTray(); }
        }

        void Refresh()
        {
            foreach (var state in controller.LiveGenerationHistory()) records[state.Id] = state;
            var stopped = controller.StoppedOperations;
            foreach (var state in stopped) records[state.Id] = state;
            foreach (var id in records.Values.Where(state => state.ManuallyStopped && !GenerationHistory.Includes(state)
                && stopped.All(job => job.Id != state.Id)).Select(state => state.Id).ToArray())
            {
                records.Remove(id);
                if (rows.Remove(id, out var removed)) list.Items.Remove(removed.Item);
            }
            var index = 0;
            foreach (var state in records.Values.OrderByDescending(item => item.GenerationHistory?.StartedUtc ?? item.UpdatedUtc))
            {
                if (!rows.TryGetValue(state.Id, out var row))
                {
                    var layout = new WpfControls.DockPanel { Margin = new(6) };
                    var icon = new WpfControls.TextBlock { MinWidth = 26, TextAlignment = TextAlignment.Center };
                    WpfControls.DockPanel.SetDock(icon, WpfControls.Dock.Right);
                    var id = state.Id;
                    var resume = new WpfControls.Button { Padding = new(12, 4, 12, 4), Margin = new(8, 0, 0, 0),
                        Content = L("EmergencyStop.Resume"), ToolTip = L("EmergencyStop.Saved") };
                    AutomationProperties.SetAutomationId(resume, "GenerationHistory.Resume." + id);
                    resume.Click += async (_, _) => await ResumeAsync(id);
                    WpfControls.DockPanel.SetDock(resume, WpfControls.Dock.Right);
                    var label = new WpfControls.TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                    layout.Children.Add(resume); layout.Children.Add(icon); layout.Children.Add(label);
                    var item = new WpfControls.ListBoxItem { Content = layout, Tag = state.Id };
                    row = (item, label, icon, resume); rows.Add(state.Id, row);
                    list.Items.Insert(index, item);
                }
                index++;
                var history = state.GenerationHistory;
                var manual = state.ManuallyStopped && stopped.Any(job => job.Id == state.Id);
                var resumable = manual && controller.CanRestoreKind(state.Kind);
                row.Resume.Visibility = resumable ? Visibility.Visible : Visibility.Collapsed;
                row.Resume.IsEnabled = !controller.BlocksNewWork;
                var files = history?.OutputPaths.Length > 0 ? string.Join(", ", history.OutputPaths.Select(Path.GetFileName)) : "—";
                var started = history?.StartedUtc?.ToLocalTime().ToString("g") ?? L("GenerationHistory.StartUnknown");
                var duration = history is null ? L("GenerationHistory.TimeUnknown") : GenerationHistory.FormatDuration(state.ElapsedSeconds);
                row.Label.Text = string.Join(" — ", new[] { GenerationHistory.Scenario(state, L), history?.ProjectName, files, started, duration,
                    manual ? L(resumable ? "EmergencyStop.Saved" : "EmergencyStop.RepeatFromStart") : null }
                    .Where(field => !string.IsNullOrWhiteSpace(field)));
                var (iconText, tooltip) = state.Phase switch
                {
                    BackgroundOperationPhase.Completed => ("✓", L("GenerationHistory.Completed")),
                    BackgroundOperationPhase.Canceled => ("✕", L(state.Detail is "GenerationHistory.ManualStop" or
                        "GenerationHistory.ManualReset" ? state.Detail : "GenerationHistory.Stopped")),
                    BackgroundOperationPhase.Failed => ("✕", L("GenerationHistory.Failed")),
                    BackgroundOperationPhase.Running => ("▶", L("GenerationHistory.Running")),
                    _ => ("⏸", L("GenerationHistory.Paused"))
                };
                if (state.Phase == BackgroundOperationPhase.Failed && !string.IsNullOrWhiteSpace(state.Detail))
                    tooltip += " — " + L(state.Detail);
                if (manual) { iconText = "■"; tooltip = L("EmergencyStop.Saved"); }
                row.Icon.Text = iconText; row.Icon.ToolTip = tooltip;
                AutomationProperties.SetName(row.Item, row.Label.Text + " — " + tooltip);
            }
        }
    }
}
