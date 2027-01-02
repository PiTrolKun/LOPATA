using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using Button = System.Windows.Controls.Button;
using ProgressBar = System.Windows.Controls.ProgressBar;

namespace AIHub.Controls;

internal sealed class MusicLoraTrainingPreparationWindow : Window
{
    private readonly string _modelsRoot;
    private readonly Func<string, string> _localize;
    private readonly MusicLoraTrainingComponents _components = new();
    private readonly CancellationTokenSource _stop;
    private readonly TextBlock _status = MusicWishUi.Text("");
    private readonly ProgressBar _progress = new() { Height = 8, Margin = new(0, 10, 0, 10) };
    private readonly StackPanel _files = new();
    private readonly Button _check;
    private readonly Button _download;
    private bool _busy;
    private bool _closing;
    private bool _canDownload;

    internal MusicLoraTrainingPreparationWindow(Window owner, string modelsRoot, Func<string, string> localize)
    {
        Owner = owner;
        _modelsRoot = modelsRoot;
        _localize = localize;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        MusicWishUi.PrepareWindow(this, T("Prepare"), "Music.Training.Prepare", 700);
        Height = 540;
        var panel = new StackPanel { Margin = new(20) };
        panel.Children.Add(MusicWishUi.Text(T("Model"), heading: true));
        panel.Children.Add(_status);
        panel.Children.Add(_progress);
        var actions = new WrapPanel();
        _check = MusicWishUi.Button(localize("Music.Verify"), "Music.Training.Verify", () => _ = VerifyAsync(false));
        _download = MusicWishUi.Button(localize("Music.Download"), "Music.Training.Download", () => _ = VerifyAsync(true));
        _download.IsEnabled = false;
        actions.Children.Add(_check);
        actions.Children.Add(_download);
        actions.Children.Add(MusicWishUi.Button(localize("Common.Cancel"), "Music.Training.Prepare.Cancel", Close));
        panel.Children.Add(actions);
        panel.Children.Add(_files);
        Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Loaded += (_, _) => _ = VerifyAsync(false);
        Closing += WhileBusy;
        Closed += (_, _) => { _stop.Dispose(); _components.Dispose(); };
    }

    private string T(string key) => _localize("Music.Training." + key);

    private async Task VerifyAsync(bool download)
    {
        if (_busy || _closing) return;
        _busy = true;
        _check.IsEnabled = _download.IsEnabled = false;
        _progress.IsIndeterminate = true;
        _status.Text = _localize(download ? "Music.Downloading" : "Music.Verifying");
        var ready = false;
        try
        {
            var progress = new Progress<ManagedModelDownloadProgress>(item =>
            {
                if (!_busy || _closing) return;
                _status.Text = item.FileName;
                _progress.IsIndeterminate = item.TotalBytes <= 0;
                if (item.TotalBytes > 0)
                    _progress.Value = Math.Clamp(100d * item.DownloadedBytes / item.TotalBytes, 0, 100);
            });
            using var auxiliary = ApplicationBackgroundOperations.Current?.BeginAuxiliary("Music.Training.ActiveTask", _stop);
            var cards = download
                ? await _components.PrepareAsync(_modelsRoot, progress, _stop.Token)
                : await _components.CheckAsync(_modelsRoot, progress, _stop.Token);
            var missing = cards.Where(card => card.Status != ManagedModelStatuses.Installed).ToArray();
            ready = cards.Count > 0 && missing.Length == 0;
            _canDownload = missing.Length > 0 && missing.All(card => card.SupportsDirectDownload);
            _files.Children.Clear();
            foreach (var card in missing)
                _files.Children.Add(MusicWishUi.Text(card.DisplayName));
            if (!ready)
            {
                var required = missing.Sum(card => Math.Max(0, card.TotalBytes - card.StoredBytes));
                _status.Text = missing.Any(card => card.Status == ManagedModelStatuses.RuntimeIncompatible)
                    ? T("CudaRequired")
                    : !_canDownload
                        ? T("ComponentError")
                        : required > 0
                            ? string.Format(CultureInfo.CurrentCulture, T("DownloadSize"), required / 1_073_741_824d)
                            : _localize("Music.Preparation.Missing");
            }
        }
        catch (OperationCanceledException) { _status.Text = T("Cancelled"); }
        catch (Exception error)
        {
            _status.Text = T("ComponentError") + "\n" + LocalizeWorkingError(error.Message);
        }
        finally
        {
            _busy = false;
            _progress.IsIndeterminate = false;
            _check.IsEnabled = true;
            _download.IsEnabled = _canDownload;
        }
        if (_closing) Close();
        else if (ready) DialogResult = true;
    }

    private string LocalizeWorkingError(string value) =>
        value.StartsWith("Music.", StringComparison.Ordinal) ? _localize(value) : value;

    private void WhileBusy(object? sender, CancelEventArgs args)
    {
        if (!_busy) return;
        args.Cancel = true;
        _closing = true;
        _stop.Cancel();
    }
}
