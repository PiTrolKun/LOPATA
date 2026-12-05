using System.Windows;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoEditor;
using Button = System.Windows.Controls.Button;

namespace AIHub.Controls.VideoEditor;

/// <summary>Standard verify/download/continue dialog. It never starts the caller after cancellation.</summary>
internal sealed class VideoPreparationWindow : Window
{
    private readonly Func<bool, IProgress<ManagedModelDownloadProgress>, CancellationToken, Task<bool>> _prepare;
    private readonly Func<string, string> _l;
    private readonly CancellationTokenSource _cancel;
    private readonly IReadOnlyDictionary<string, string>? _componentNames;
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 12) };
    private readonly System.Windows.Controls.ProgressBar _progress = new() { Height = 7, Margin = new(0, 10, 0, 10) };
    private readonly Button _verify, _download;
    private readonly FrameworkElement? _choices;
    private bool _busy, _closing;
    private int _attempt;
    internal VideoPreparationWindow(Window owner, Func<string, string> localize, string name,
        Func<bool, IProgress<ManagedModelDownloadProgress>, CancellationToken, Task<bool>> prepare, CancellationToken token,
        string? details = null, IReadOnlyDictionary<string, string>? componentNames = null, FrameworkElement? choices = null,
        bool autoVerify = true, bool autoDownload = false)
    {
        _prepare = prepare; _l = localize; _cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        _componentNames = componentNames; _choices = choices;
        MusicWishUi.PrepareWindow(this, T("ModelPreparation"), "VideoEditor.Preparation", 760); Height = 380; MinHeight = 300;
        Owner = owner; Resources.MergedDictionaries.Insert(0, owner.Resources);
        var panel = new StackPanel { Margin = new(24) }; panel.Children.Add(MusicWishUi.Text(name, true)); panel.Children.Add(MusicWishUi.Text(T("PreparationHint")));
        if (choices is not null) { Height = 485; panel.Children.Add(choices); }
        if (details is not null)
        {
            Height = 650;
            panel.Children.Add(new ScrollViewer { Content = MusicWishUi.Text(details), Height = 245,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        panel.Children.Add(_status); panel.Children.Add(_progress);
        var actions = new WrapPanel();
        _verify = MusicWishUi.Button(T("VerifyModels"), "VideoEditor.Preparation.Verify", () => _ = ExecuteAsync(false));
        _download = MusicWishUi.Button(T("DownloadModels"), "VideoEditor.Preparation.Download", () => _ = ExecuteAsync(true));
        actions.Children.Add(_verify); actions.Children.Add(_download); actions.Children.Add(MusicWishUi.Button(T("CancelPreparation"), "VideoEditor.Preparation.Cancel", Close)); panel.Children.Add(actions);
        Content = details is null ? panel : new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (autoVerify || autoDownload) Loaded += (_, _) => _ = ExecuteAsync(autoDownload);
        Closing += (_, e) => { if (_busy) { e.Cancel = true; _closing = true; _cancel.Cancel(); } };
        Closed += (_, _) => { _cancel.Cancel(); _cancel.Dispose(); };
    }
    private string T(string key) => _l("VideoEditor." + key);
    internal async Task RunChoiceActionAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        _verify.IsEnabled = _download.IsEnabled = false;
        if (_choices is not null) _choices.IsEnabled = false;
        try { await action(); }
        finally
        {
            _busy = false;
            _verify.IsEnabled = _download.IsEnabled = true;
            if (_choices is not null) _choices.IsEnabled = true;
            if (_closing) Close();
        }
    }

    internal async Task ExecuteAsync(bool download)
    {
        if (_busy) return; _busy = true; _verify.IsEnabled = _download.IsEnabled = false; _progress.IsIndeterminate = true;
        if (_choices is not null) _choices.IsEnabled = false;
        var attempt = ++_attempt;
        _status.Text = T("CheckingModels");
        try {
            var ready = await _prepare(download, new Progress<ManagedModelDownloadProgress>(p => {
                if (!_busy || _closing || attempt != _attempt) return;
                var downloading = p.Stage == "downloading";
                var stage = T(p.Stage switch {
                    "downloading" => "PreparationDownloading",
                    "restarting" => "PreparationRestarting",
                    "unpacking" => "PreparationUnpacking",
                    _ => "CheckingModels"
                });
                var amount = downloading && p.TotalBytes > 0
                    ? $"{ComponentCardViewModel.FormatBytes(p.DownloadedBytes)} / {ComponentCardViewModel.FormatBytes(p.TotalBytes)}"
                    : null;
                var speed = downloading && p.BytesPerSecond > 0
                    ? string.Format(T("PreparationSpeed"), ComponentCardViewModel.FormatBytes((long)p.BytesPerSecond))
                    : null;
                _status.Text = string.Join(" · ", new[] { stage, _componentNames?.GetValueOrDefault(p.ModelArtifactId),
                    p.FileName, amount, speed }.Where(value => !string.IsNullOrWhiteSpace(value)));
                _progress.IsIndeterminate = amount is null;
                if (amount is not null) _progress.Value = Math.Clamp(100d * p.DownloadedBytes / p.TotalBytes, 0, 100);
            }), _cancel.Token);
            _cancel.Token.ThrowIfCancellationRequested();
            if (ready) { _busy = false; DialogResult = true; return; }
            _status.Text = T("ModelsMissing");
        }
        catch (OperationCanceledException) { _status.Text = T("Interrupted"); }
        catch (Exception error) { VideoErrors.Report(error); _status.Text = T("PreparationFailed") + "\n" + (error.Message.StartsWith("VideoEditor.", StringComparison.Ordinal) ? _l(error.Message) : error.Message); }
        finally { _busy = false; _progress.IsIndeterminate = false; _progress.Value = 0; _verify.IsEnabled = _download.IsEnabled = true; if (_choices is not null) _choices.IsEnabled = true; if (_closing) Close(); }
    }
}
