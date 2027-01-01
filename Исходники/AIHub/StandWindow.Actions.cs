using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.Diagnostics;
using MessageBox = System.Windows.MessageBox;

namespace AIHub;

internal sealed partial class StandWindow
{
    private CancellationTokenSource? _operation;
    private bool _exporting, _closed;
    private int _historyRequest;

    private string Localized(string category, string value)
    {
        var key = "Stand." + category + "." + value;
        var label = _text(key);
        return label == key ? value : label;
    }

    private string Step(string step) => Localized("Step", step);
    private string Summary(StandResult result) => result.StartedUtc.ToLocalTime().ToString("g") + "   ·   " +
        Localized("Status", result.Status);

    private void PresentResult(StandResult result, StandResult? previous)
    {
        var outcome = Label(Localized("Status", result.Status), 20, true);
        AutomationProperties.SetAutomationId(outcome, "Stand.Result");
        _details.Children.Add(outcome);
        _details.Children.Add(Label(result.Code + "   ·   " + result.StartedUtc.ToLocalTime().ToString("G"), 14, muted: true));
        _details.Children.Add(Label(Localized("Comparison", result.Comparison), 15, true));
        if (result.Step is { Length: > 0 } step)
            _details.Children.Add(Label(T(result.Status == "interrupted" ? "LastStep" : "ResultStep", Step(step))));
        if (result.Status == "interrupted") _details.Children.Add(Label(T("Incomplete")));
        if (result.Reason is { Length: > 0 } reason)
        {
            var hint = Localized("Reason", reason);
            if (hint != reason) _details.Children.Add(Label(hint));
            _details.Children.Add(Label(T("ReasonCode", reason), 14, muted: true));
            if (CanReviewTerms(result))
            {
                var terms = Command("ReviewTerms", T("ReviewTerms"));
                terms.Click += async (_, _) => await ReviewTermsAsync(result, terms);
                _details.Children.Add(terms);
            }
            if (_openComponents != null && reason is "ClipComponents" or "ClipGpu"
                or "audio.component" or "audio.missing" or "audio.revision")
            {
                var open = Command("Components", T("Components"));
                open.Click += (_, _) =>
                {
                    if (_operation != null) return;
                    Close();
                    _openComponents();
                };
                _details.Children.Add(open);
            }
        }
        if (previous != null && previous.Code == result.Code && previous.RunId != result.RunId)
        {
            string Describe(StandResult run) => string.Join(" · ", new[] { Summary(run), Localized("Comparison", run.Comparison),
                run.Step == null ? null : Step(run.Step), run.Reason }.Where(value => !string.IsNullOrWhiteSpace(value)));
            _details.Children.Add(Label(T("Before", Describe(previous)), 14, top: 6));
            _details.Children.Add(Label(T("After", Describe(result)), 14));
        }
        _details.Children.Add(Label(T("Contents"), 14, true, top: 6));
        _details.Children.Add(Label(T("Report"), 14, muted: true));
        _details.Children.Add(new Separator { Margin = new(0, 7, 0, 14) });
    }

    private async Task LoadHistoryAsync()
    {
        int request = ++_historyRequest;
        try
        {
            var items = await Task.Run(StandService.History);
            if (_closed || request != _historyRequest) return;
            ShowHistory(items);
        }
        catch (Exception)
        {
            if (!_closed && request == _historyRequest) _historyNotice.Text = T("HistoryError");
        }
    }

    private void ShowHistory(IReadOnlyList<StandResult> items)
    {
        _history.Children.Clear();
        _historyNotice.Text = T(items.Count == 0 ? "HistoryEmpty" :
            items.Any(x => x.Status == "interrupted") ? "HistoryInterrupted" : "HistoryHint");
        var ordered = items.OrderByDescending(item => item.StartedUtc).ToArray();
        int shown = 0;
        void Page()
        {
            foreach (var item in ordered.Skip(shown).Take(20))
            {
                var button = Choice("History." + item.RunId, item.Code, Summary(item), false);
                button.Click += (_, _) =>
                {
                    if (_operation != null) return;
                    _changingQuery = true;
                    try { _search.Clear(); }
                    finally { _changingQuery = false; }
                    var cases = StandService.Cases;
                    SelectCase(cases, cases.FirstOrDefault(x => x.Code == item.Code), item);
                    _review.BringIntoView();
                };
                _history.Children.Add(button);
                shown++;
            }
            if (shown >= ordered.Length) return;
            var more = Command("More", T("More"));
            more.Click += (_, _) => { _history.Children.Remove(more); Page(); };
            _history.Children.Add(more);
        }
        Page();
    }

    private void UpdateActions()
    {
        var busy = _operation != null;
        _library.IsEnabled = !busy;
        _run.Visibility = !busy && _selected != null ? Visibility.Visible : Visibility.Collapsed;
        _run.Content = T(_result == null ? "Run" : "Repeat");
        AutomationProperties.SetName(_run, (string)_run.Content);
        _save.Visibility = !busy && _result != null ? Visibility.Visible : Visibility.Collapsed;
        _stop.Visibility = _work.Visibility = _progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        _stop.IsEnabled = _operation?.IsCancellationRequested == false;
        _progress.IsIndeterminate = busy;
        _progress.Value = 0;
    }

    private void RequestStop()
    {
        if (_operation is not { IsCancellationRequested: false } current) return;
        _stop.IsEnabled = false;
        _work.Text = T("Stopping");
        current.Cancel();
    }

    private void ConfirmClose(object? sender, CancelEventArgs args)
    {
        if (_operation == null || ApplicationBackgroundOperations.ExitToken.IsCancellationRequested) return;
        args.Cancel = true;
        if (!_operation.IsCancellationRequested &&
            MessageBox.Show(this, T("StopQuestion"), Title, MessageBoxButton.YesNo,
                MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes) RequestStop();
    }

    private void DisplayProgress(StandProgress update)
    {
        if (!double.IsFinite(update.Value)) return;
        _progress.IsIndeterminate = false;
        _progress.Value = Math.Clamp(update.Value, 0, 1);
        _work.Text = T("Progress", update.Code, Step(update.Step), update.Attempt, _progress.Value);
    }

    private async Task RunSelectedAsync()
    {
        if (_operation != null || _closed || _selected is not { } selected) return;
        if (ApplicationBackgroundOperations.Current is { BlocksNewWork: true })
        {
            _message.Text = T("Busy");
            return;
        }
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _operation = cancel;
        var previous = _result;
        _result = null;
        _message.Text = "";
        _work.Text = T("Starting", selected.Code);
        Present();
        UpdateActions();
        try
        {
            var (root, connections) = _settings();
            var progress = new Progress<StandProgress>(update =>
            {
                if (!_closed && ReferenceEquals(cancel, _operation) && !cancel.IsCancellationRequested) DisplayProgress(update);
            });
            var result = await Task.Run(() => StandService.RunAsync(selected.Code, root, connections, progress, cancel.Token));
            if (_closed) return;
            _result = result;
            Present(previous);
            _review.BringIntoView();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { _message.Text = T("Status.cancelled"); }
        catch (Exception) { _message.Text = T("RunError"); }
        finally
        {
            _operation = null;
            if (!_closed)
            {
                UpdateActions();
                await LoadHistoryAsync();
            }
        }
    }

    internal static bool NewZip(string file) => Path.IsPathFullyQualified(file) &&
        Path.GetExtension(file).Equals(".zip", StringComparison.OrdinalIgnoreCase) && !File.Exists(file) && !Directory.Exists(file);

    private async Task SaveSelectedAsync()
    {
        if (_operation != null || _closed || _result is not { } result) return;
        try
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = T("Save"), Filter = T("ZipFilter") + "|*.zip", FileName = Path.GetFileName(result.FileName),
                AddExtension = true, DefaultExt = ".zip", OverwritePrompt = false, CheckPathExists = true
            };
            dialog.FileOk += (_, args) =>
            {
                if (NewZip(dialog.FileName)) return;
                args.Cancel = true;
                MessageBox.Show(this, T("NewZip"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            };
            if (dialog.ShowDialog(this) != true || !NewZip(dialog.FileName)) return;
            var destination = dialog.FileName;
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
            _operation = cancel;
            _exporting = true;
            _message.Text = "";
            _work.Text = T("Saving");
            UpdateActions();
            await Task.Run(() => StandService.ExportAsync(result, destination, cancel.Token));
            _message.Text = T("Saved", Path.GetFileName(destination));
        }
        catch (OperationCanceledException) { _message.Text = T("SaveCancelled"); }
        catch (Exception) { _message.Text = T("SaveError"); }
        finally
        {
            if (_exporting)
            {
                _exporting = false;
                _operation = null;
                if (!_closed) UpdateActions();
            }
        }
    }
}
