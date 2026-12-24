using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ProgressBar = System.Windows.Controls.ProgressBar;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ProfessionalImages;

internal sealed class ProfessionalImagePreparationControl : UserControl
{
    internal sealed record Presentation(string AutomationPrefix, string TitleKey, string HintKey, string ContinueKey,
        bool Optional = false);

    private const string LocalizationPrefix = "ProfessionalImage.Preparation.";
    private static readonly Presentation DefaultPresentation = new("ProfessionalImage.Preparation",
        LocalizationPrefix + "Title", LocalizationPrefix + "Hint", LocalizationPrefix + "Continue");

    private enum Operation { Check, Download, Remove }

    private sealed record Row(ProfessionalImagePreparationItem Item, TextBlock Use, TextBlock State, Button Download, Button Remove)
    {
        internal string StateKey { get; set; } = "Waiting";
        internal bool CanRemove { get; set; }
    }

    private Func<string, string> _localize;
    private readonly Func<VisualModelRemovalPlan, bool> _confirmRemoval;
    private readonly Presentation _presentation;
    private readonly List<Row> _rows = [];
    private readonly TextBlock _title = new() { FontSize = 24, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 16) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ProgressBar _progress = new() { Maximum = 100, Height = 8, Margin = new(0, 6, 0, 12) };
    private readonly Button _check;
    private readonly Button _continue;
    private CancellationTokenSource? _operation;
    private bool _checked;
    private bool _closed;

    internal event Action? ContinueRequested;

    internal ProfessionalImagePreparationControl(Func<string, string> localize,
        IEnumerable<ProfessionalImagePreparationItem> items, Func<VisualModelRemovalPlan, bool>? confirmRemoval = null,
        Presentation? presentation = null)
    {
        _localize = localize;
        _confirmRemoval = confirmRemoval ?? ConfirmRemoval;
        _presentation = presentation ?? DefaultPresentation;
        _check = Action("Check");
        _continue = Action("Continue");
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        AutomationProperties.SetAutomationId(this, AutomationId("Page"));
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
            AutomationProperties.SetAutomationId(state, AutomationId("State." + item.Id));
            details.Children.Add(use);
            details.Children.Add(state);
            row.Children.Add(details);
            var download = Action("Download." + item.Id);
            var remove = Action("Remove." + item.Id);
            var entry = new Row(item, use, state, download, remove);
            download.Click += async (_, _) => await RunAsync(Operation.Download, entry);
            remove.Click += async (_, _) => await RunAsync(Operation.Remove, entry);
            var rowActions = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            rowActions.Children.Add(download);
            rowActions.Children.Add(remove);
            Grid.SetColumn(rowActions, 1);
            row.Children.Add(rowActions);
            var card = new Border { Child = row, BorderThickness = new(1), CornerRadius = new(6), Margin = new(0, 0, 0, 8) };
            card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            content.Children.Add(card);
            _rows.Add(entry);
        }
        content.Children.Add(_status);
        content.Children.Add(_progress);
        var actions = new WrapPanel();
        _check.Visibility = _rows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        actions.Children.Add(_check);
        actions.Children.Add(_continue);
        content.Children.Add(actions);
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        _check.Click += async (_, _) => await CheckAsync();
        _continue.Click += (_, _) =>
        {
            if ((_checked || _presentation.Optional) && _operation is null && !_closed) ContinueRequested?.Invoke();
        };
        Loaded += async (_, _) =>
        {
            if (!_checked && !_presentation.Optional) await CheckAsync();
        };
        Refresh();
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        Refresh();
    }

    internal Task CheckAsync() => RunAsync(Operation.Check);

    internal void Cancel()
    {
        _closed = true;
        _operation?.Cancel();
    }

    private async Task RunAsync(Operation action, Row? target = null)
    {
        if (_closed || _operation is not null) return;
        if (action == Operation.Remove && target is not { CanRemove: true }) return;
        using var audit = ComponentAudit.CaptureOperation();
        using var operation = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _operation = operation;
        _status.Text = action switch
        {
            Operation.Download => T("Downloading"),
            Operation.Remove => _localize("Music.Models.Remove.Preparing"),
            _ => T("Checking")
        };
        _progress.IsIndeterminate = true;
        Refresh();
        string? outcome = null;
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
            if (action == Operation.Download) await PrepareAsync(target!, true, progress, operation.Token);
            if (action == Operation.Remove) outcome = await RemoveAsync(target!, operation.Token);
            foreach (var row in _rows)
            {
                operation.Token.ThrowIfCancellationRequested();
                if (action != Operation.Download || row != target) await PrepareAsync(row, false, null, operation.Token);
                if (!_closed) Refresh();
            }
            _checked = true;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested) { }
        finally
        {
            _operation = null;
            _status.Text = outcome ?? "";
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
                "Generation.StorageRequired" or "ThrowingGames.Music.StorageRequired" => "StorageRequired",
                "Generation.Qwen.EngineSetRequired" => "EngineRequired",
                "Generation.Ideogram.Gpu" => error.Message,
                _ => "Failed"
            };
        }
        try { row.CanRemove = row.Item.HasRemovableFiles is { } inspect && await inspect(token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            row.CanRemove = false;
            ComponentAuditFailures.Report(error);
        }
    }

    private async Task<string?> RemoveAsync(Row row, CancellationToken token)
    {
        var deleting = false;
        try
        {
            var plan = await row.Item.ReviewRemoval!(token);
            token.ThrowIfCancellationRequested();
            if (plan is null) return _localize("Generation.Remove.Unavailable");
            if (!_confirmRemoval(plan)) return null;
            token.ThrowIfCancellationRequested();
            using var lease = ModelStorageWorkGate.Current.TryBeginTransfer();
            if (lease is null) return T("RemovalBusy");
            deleting = true;
            _status.Text = _localize("Music.Models.Remove.Removing");
            var bytes = await Task.Run(plan.Remove, token);
            return string.Format(_localize("Music.Models.Remove.Done"), ComponentCardViewModel.FormatBytes(bytes));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            OwnedProcessRegistry.Log("professional_model_remove_failed", row.Item.Id, detail: error.Message);
            return _localize(deleting ? "Music.Models.Remove.PartialFailure" : "Music.Models.Remove.Blocked");
        }
    }

    private bool ConfirmRemoval(VisualModelRemovalPlan plan)
    {
        if (Window.GetWindow(this) is not { } owner) return false;
        var files = string.Join("\n", plan.Components.Select(name => "• " + name));
        var message = string.Format(_localize("Generation.Remove.Confirm"), plan.Name, files,
            ComponentCardViewModel.FormatBytes(plan.Bytes));
        if (plan.Preserved.Length > 0)
            message += "\n\n" + _localize("Music.Models.Remove.Shared") + "\n" + string.Join("\n", plan.Preserved);
        return new ModelRemovalConfirmationDialog(owner, _localize("Generation.Remove.Title"), message,
            _localize("Common.Cancel"), _localize("Music.Models.Remove.Action")).ShowDialog() == true;
    }

    private void Refresh()
    {
        _title.Text = _localize(_presentation.TitleKey);
        _hint.Text = _localize(_presentation.HintKey);
        var busy = _operation is not null;
        _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _check.Content = T("Check");
        _check.IsEnabled = !busy;
        _continue.Content = _localize(_presentation.ContinueKey);
        _continue.IsEnabled = (_checked || _presentation.Optional) && !busy;
        foreach (var row in _rows)
        {
            row.Use.Text = row.Item.UseKey.Contains('.') ? _localize(row.Item.UseKey) : T(row.Item.UseKey);
            row.State.Text = row.StateKey.Contains('.') ? _localize(row.StateKey) : T(row.StateKey);
            row.Download.Content = T(row.StateKey == "MissingProjector" ? "DownloadProjector" : "Download");
            row.Download.Visibility = row.StateKey is "Ready" or "Generation.Ideogram.Gpu"
                ? Visibility.Collapsed : Visibility.Visible;
            row.Download.IsEnabled = _checked && !busy && row.StateKey is not ("EngineRequired" or "StorageRequired");
            row.Remove.Content = T("Remove");
            row.Remove.Visibility = row.CanRemove ? Visibility.Visible : Visibility.Collapsed;
            row.Remove.IsEnabled = _checked && !busy && row.Item.ReviewRemoval is not null;
        }
    }

    private string T(string key) => _localize(LocalizationPrefix + key);

    private string AutomationId(string suffix) => _presentation.AutomationPrefix + "." + suffix;

    private Button Action(string id)
    {
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 4, 8, 4), Padding = new(14, 8, 14, 8) };
        AutomationProperties.SetAutomationId(button, AutomationId(id));
        return button;
    }
}
