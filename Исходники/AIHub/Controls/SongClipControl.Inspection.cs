using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private readonly StackPanel _inspectionButtons = new()
    {
        Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, Margin = new(0, 5, 0, 0)
    };
    private readonly List<TextBlock> _inspectionLabels = [];
    private SongClipInspectionWindow? _inspectionWindow;
    private SongClipInspection? _inspection;

    private Grid BuildInspectionStrip(SongClipFrameStrip strip)
    {
        var grid = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
        grid.ColumnDefinitions.Add(new());
        grid.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        Grid.SetColumn(_inspectionButtons, 1);
        grid.Children.Add(strip);
        grid.Children.Add(_inspectionButtons);
        Add("Story", "\uE82D", false);
        Add("Script", "\uE916", true);
        return grid;

        void Add(string key, string symbol, bool script)
        {
            var id = "Inspect.Open" + key;
            var button = Button(id, () => OpenInspection(script), id);
            button.ToolTip = button.Content;
            AutomationProperties.SetHelpText(button, _l("SongClip." + id));
            button.Padding = new(10, 5, 10, 5);
            button.MinWidth = 0;
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = symbol, FontFamily = new("Segoe MDL2 Assets"), FontSize = 17,
                VerticalAlignment = VerticalAlignment.Center });
            var label = new TextBlock { Text = _l("SongClip.Inspect." + key), Margin = new(7, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center };
            _inspectionLabels.Add(label);
            row.Children.Add(label);
            button.Content = row;
            _inspectionButtons.Children.Add(button);
        }
    }

    private void FitInspectionButtons(double available)
    {
        foreach (var label in _inspectionLabels)
            label.Visibility = available < 1150 ? Visibility.Collapsed : Visibility.Visible;
    }

    private SongClipInspectionFeed ObserveInspection(SongClipAttempt attempt) => new(attempt, update =>
    {
        if (Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!ReferenceEquals(attempt, _generationAttempt)) return;
            _inspection = update;
            _inspectionWindow?.Present(new SongClipInspectionDocument(attempt, update, _l));
        });
    });

    private void OpenInspection(bool script)
    {
        if (_generationAttempt is not { } attempt || attempt.ProjectId != _project.Id ||
            !CanInspectGeneration(OwnOperationState) || _inspection is null || Window.GetWindow(this) is not { } owner) return;
        if (_inspectionWindow is { } opened && opened.Script == script)
        {
            opened.Activate();
            return;
        }
        _inspectionWindow?.Close();
        var document = new SongClipInspectionDocument(attempt, _inspection, _l);
        var window = new SongClipInspectionWindow(owner, document, script, _store);
        window.Closed += (_, _) => { if (_inspectionWindow == window) _inspectionWindow = null; };
        _inspectionWindow = window;
        RefreshInspectionFrames();
        window.Show();
    }

    private void RefreshInspectionFrames()
    {
        if (_inspectionWindow == null || _frames.AttemptId != _generationAttempt?.Id || _received == 0) return;
        var live = _frames[_received - 1].Scene;
        _inspectionWindow.SetFrames(_review >= 0 ? _frames[_review].Scene : live, live, _review >= 0);
    }
}
