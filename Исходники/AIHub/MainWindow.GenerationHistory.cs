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
        var rows = new Dictionary<string, (WpfControls.ListBoxItem Item, WpfControls.TextBlock Label, WpfControls.TextBlock Icon)>(StringComparer.Ordinal);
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

        void Refresh()
        {
            foreach (var state in controller.LiveGenerationHistory()) records[state.Id] = state;
            var index = 0;
            foreach (var state in records.Values.OrderByDescending(item => item.GenerationHistory?.StartedUtc ?? item.UpdatedUtc))
            {
                if (!rows.TryGetValue(state.Id, out var row))
                {
                    var layout = new WpfControls.DockPanel { Margin = new(6) };
                    var icon = new WpfControls.TextBlock { MinWidth = 26, TextAlignment = TextAlignment.Center };
                    WpfControls.DockPanel.SetDock(icon, WpfControls.Dock.Right);
                    var label = new WpfControls.TextBlock { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
                    layout.Children.Add(icon); layout.Children.Add(label);
                    var item = new WpfControls.ListBoxItem { Content = layout, Tag = state.Id };
                    row = (item, label, icon); rows.Add(state.Id, row);
                    list.Items.Insert(index, item);
                }
                index++;
                var history = state.GenerationHistory;
                var files = history?.OutputPaths.Length > 0 ? string.Join(", ", history.OutputPaths.Select(Path.GetFileName)) : "—";
                var started = history?.StartedUtc?.ToLocalTime().ToString("g") ?? L("GenerationHistory.StartUnknown");
                var elapsed = TimeSpan.FromSeconds(state.ElapsedSeconds);
                var duration = history is null ? L("GenerationHistory.TimeUnknown") : $"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
                row.Label.Text = string.Join(" — ", new[] { GenerationHistory.Scenario(state, L), history?.ProjectName, files, started, duration }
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
                row.Icon.Text = iconText; row.Icon.ToolTip = tooltip;
                AutomationProperties.SetName(row.Item, row.Label.Text + " — " + tooltip);
            }
        }
    }
}
