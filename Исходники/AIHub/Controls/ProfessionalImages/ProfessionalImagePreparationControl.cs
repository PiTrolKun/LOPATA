using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ProgressBar = System.Windows.Controls.ProgressBar;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ProfessionalImages;

internal sealed class ProfessionalImagePreparationControl : UserControl
{
    private sealed record Row(ProfessionalImagePreparationItem Item, TextBlock Use, TextBlock State, Button Download)
    {
        internal string StateKey { get; set; } = "Waiting";
    }

    private Func<string, string> _localize;
    private readonly List<Row> _rows = [];
    private readonly TextBlock _title = new() { FontSize = 24, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 16) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Maximum = 100, Height = 8, Margin = new(0, 6, 0, 12) };
    private readonly Button _check = Action("Check");
    private readonly Button _continue = Action("Continue");
    private CancellationTokenSource? _operation;
    private bool _checked;
    private bool _closed;

    internal event Action? ContinueRequested;

    internal ProfessionalImagePreparationControl(Func<string, string> localize,
        IEnumerable<ProfessionalImagePreparationItem> items)
    {
        _localize = localize;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        AutomationProperties.SetAutomationId(this, "ProfessionalImage.Preparation.Page");
        var content = new StackPanel { MaxWidth = 860, Margin = new(24) };
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _continue.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        content.Children.Add(_title);
        content.Children.Add(_hint);
        foreach (var item in items)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            var details = new StackPanel { Margin = new(12, 10, 12, 10) };
            var name = new TextBlock { Text = item.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            name.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            details.Children.Add(name);
            var use = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) };
            var state = new TextBlock { Margin = new(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap };
            use.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            state.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            AutomationProperties.SetAutomationId(state, "ProfessionalImage.Preparation.State." + item.Id);
            details.Children.Add(use);
            details.Children.Add(state);
            row.Children.Add(details);
            var download = Action("Download." + item.Id);
            download.VerticalAlignment = VerticalAlignment.Center;
            var entry = new Row(item, use, state, download);
            download.Click += async (_, _) => await RunAsync(entry);
            Grid.SetColumn(download, 1);
            row.Children.Add(download);
            var card = new Border { Child = row, BorderThickness = new(1), CornerRadius = new(6), Margin = new(0, 0, 0, 8) };
            card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            content.Children.Add(card);
            _rows.Add(entry);
        }
        content.Children.Add(_status);
        content.Children.Add(_progress);
        var actions = new WrapPanel();
        actions.Children.Add(_check);
        actions.Children.Add(_continue);
        content.Children.Add(actions);
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _check.Click += async (_, _) => await CheckAsync();
        _continue.Click += (_, _) =>
        {
            if (_checked && _operation is null && !_closed) ContinueRequested?.Invoke();
        };
        Loaded += async (_, _) =>
        {
            if (!_checked) await CheckAsync();
        };
        Refresh();
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        Refresh();
    }

    internal Task CheckAsync() => RunAsync();

    internal void Cancel()
    {
        _closed = true;
        _operation?.Cancel();
    }

    private async Task RunAsync(Row? download = null)
    {
        if (_closed || _operation is not null) return;
        using var audit = ComponentAudit.CaptureOperation();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _operation = operation;
        _status.Text = T(download is null ? "Checking" : "Downloading");
        _progress.IsIndeterminate = true;
        Refresh();
        try
        {
            var progress = new Progress<ManagedModelDownloadProgress>(item =>
            {
                if (_closed || _operation != operation) return;
                _progress.IsIndeterminate = item.Stage != "downloading" || item.TotalBytes <= 0;
                if (!_progress.IsIndeterminate)
                    _progress.Value = Math.Clamp(100d * item.DownloadedBytes / item.TotalBytes, 0, 100);
                _status.Text = T(_progress.IsIndeterminate ? "Checking" : "Downloading") + " · " + item.FileName;
            });
            if (download is not null) await PrepareAsync(download, true, progress, operation.Token);
            foreach (var row in _rows)
            {
                operation.Token.ThrowIfCancellationRequested();
                if (row != download) await PrepareAsync(row, false, null, operation.Token);
                if (!_closed) Refresh();
            }
            _checked = true;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        finally
        {
            _operation = null;
            _status.Text = "";
            if (!_closed) Refresh();
        }
    }

    private static async Task PrepareAsync(Row row, bool download, IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken token)
    {
        try { row.StateKey = (await row.Item.Prepare(download, progress, token)).ToString(); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { row.StateKey = "Canceled"; }
        catch (Exception error)
        {
            ComponentAuditFailures.Report(error);
            row.StateKey = error.Message switch
            {
                "Generation.StorageRequired" => "StorageRequired",
                "Generation.Qwen.EngineSetRequired" => "EngineRequired",
                _ => "Failed"
            };
        }
    }

    private void Refresh()
    {
        _title.Text = T("Title");
        _hint.Text = T("Hint");
        var busy = _operation is not null;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _check.Content = T("Check");
        _check.IsEnabled = !busy;
        _continue.Content = T("Continue");
        _continue.IsEnabled = _checked && !busy;
        foreach (var row in _rows)
        {
            row.Use.Text = T(row.Item.UseKey);
            row.State.Text = T(row.StateKey);
            row.Download.Content = T(row.StateKey == "MissingProjector" ? "DownloadProjector" : "Download");
            row.Download.Visibility = row.StateKey == "Ready" ? Visibility.Collapsed : Visibility.Visible;
            row.Download.IsEnabled = _checked && !busy && row.StateKey is not ("EngineRequired" or "StorageRequired");
        }
    }

    private string T(string key) => _localize("ProfessionalImage.Preparation." + key);

    private static Button Action(string id)
    {
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 8, 4), Padding = new(14, 8, 14, 8) };
        AutomationProperties.SetAutomationId(button, "ProfessionalImage.Preparation." + id);
        return button;
    }
}
