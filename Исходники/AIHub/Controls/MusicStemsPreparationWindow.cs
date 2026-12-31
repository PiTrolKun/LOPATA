using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Controls;

/// <summary>Standard verify/download interaction; successful preparation closes automatically.</summary>
public sealed class MusicStemsPreparationWindow : Window
{
    private readonly CancellationTokenSource _cancel;
    private readonly TextBlock _status = MusicWishUi.Text("");
    private readonly System.Windows.Controls.ProgressBar _progress = new() { Height = 8, Margin = new(0, 12, 0, 12) };
    private readonly System.Windows.Controls.Button _verify, _download;
    private readonly Func<string, string> _l;
    private bool _busy, _closing, _standard;
    private readonly bool _vulkan;
    private readonly System.Windows.Controls.Button? _useStandard;
    public MusicStemsPreparationWindow(Window? owner, Func<string, string> localize, CancellationToken token)
        : this(owner, localize, token, false) { }

    private MusicStemsPreparationWindow(Window? owner, Func<string, string> localize, CancellationToken token, bool vulkan)
    {
        _vulkan = vulkan;
        _l = localize; _cancel = CancellationTokenSource.CreateLinkedTokenSource(token);
        MusicWishUi.PrepareWindow(this, _l("Music.Stems.Title"), "Music.Stems.Preparation", 700); Height = 380;
        if (owner is not null) Owner = owner;
        var root = new StackPanel { Margin = new(22) }; root.Children.Add(MusicWishUi.Text(_l(_vulkan ? "Music.Resing.SeparationHint" : "Music.Stems.EnableHint")));
        root.Children.Add(_status); root.Children.Add(_progress);
        var actions = new WrapPanel();
        _verify = MusicWishUi.Button(_l("Music.Verify"), "Music.Stems.Verify", () => _ = RunAsync(false));
        _download = MusicWishUi.Button(_l("Music.Download"), "Music.Stems.Download", () => _ = RunAsync(true));
        actions.Children.Add(_verify); actions.Children.Add(_download);
        if (_vulkan)
        {
            _verify.Content = _l("Music.Resing.UseFast");
            _download.Content = _l("Music.Resing.DownloadFast");
            if (MusicSeparationRuntime.Installed) _download.Visibility = Visibility.Collapsed;
            else _verify.Visibility = Visibility.Collapsed;
            _useStandard = MusicWishUi.Button(_l("Music.Resing.UseClassic"), "Music.Stems.Standard",
                () => { _standard = true; DialogResult = false; });
            actions.Children.Add(_useStandard);
        }
        actions.Children.Add(MusicWishUi.Button(_l("Music.Lora.Cancel"), "Music.Stems.Cancel", Close)); root.Children.Add(actions); Content = root;
        if (!_vulkan) Loaded += (_, _) => _ = RunAsync(false);
        Closing += (_, e) => { if (_busy) { e.Cancel = true; _closing = true; _cancel.Cancel(); } };
        Closed += (_, _) => { _cancel.Cancel(); _cancel.Dispose(); };
    }
    private async Task RunAsync(bool download)
    {
        if (_busy) return; _busy = true; _download.IsEnabled = _verify.IsEnabled = false; _progress.IsIndeterminate = true;
        if (_useStandard is not null) _useStandard.IsEnabled = false;
        try {
            var progress = new Progress<ComponentDownloadProgress>(p => {
                _status.Text = p.ComponentId + " · " + p.Stage; _progress.IsIndeterminate = p.TotalBytes <= 0;
                if (p.TotalBytes > 0) _progress.Value = 100d * p.DownloadedBytes / p.TotalBytes;
            });
            if (_vulkan)
            {
                await ComponentLicenseGate.EnsureAsync(MusicSeparationRuntime.Model.LicenseIds, _cancel.Token);
                await MusicSeparationRuntime.VerifyToolsAsync(MusicSeparationRuntime.DirectoryPath, _cancel.Token);
                await VulkanSeparatorProcess.ProbeAsync(_ => { }, _cancel.Token);
                await MusicSeparationRuntime.PrepareAsync(download, progress, _cancel.Token);
            }
            else await MusicStemsCatalog.PrepareAsync(download, progress, _cancel.Token);
            _busy = false; DialogResult = true;
        }
        catch (OperationCanceledException) { _status.Text = _l("Music.Lora.Cancelled"); }
        catch (Exception error)
        {
            if (_vulkan && error.Message != "Music.Resing.SeparationGpu") _download.Visibility = Visibility.Visible;
            _status.Text = !_vulkan ? _l("Music.Preparation.Missing") + "\n" + error.Message :
                _l(error.Message.StartsWith("Music.Resing.", StringComparison.Ordinal) ? error.Message : "Music.Resing.SeparationRuntime");
        }
        finally
        {
            _busy = false;
            _download.IsEnabled = _verify.IsEnabled = true;
            if (_useStandard is not null) _useStandard.IsEnabled = true;
            _progress.IsIndeterminate = false;
            if (_closing) Close();
        }
    }

    // True = verified Vulkan, false = verified ONNX, null = cancel. Downloads only on explicit request.
    internal static async Task<bool?> ChooseAsync(FrameworkElement view, Func<string, string> l, CancellationToken token,
        bool preferVulkan, bool offerDownload, bool chooseProfile = false)
    {
        if (preferVulkan && MusicSeparationRuntime.Available)
        {
            if (!chooseProfile && MusicSeparationRuntime.Installed)
            {
                try
                {
                    await MusicSeparationRuntime.PrepareAsync(false, null, token);
                    await VulkanSeparatorProcess.ProbeAsync(_ => { }, token);
                    return true;
                }
                catch (OperationCanceledException) { return null; }
                catch (Exception ex) when (MusicVulkanStems.DeviceFailure(ex)) { offerDownload = true; }
            }
            if (offerDownload)
            {
                var dialog = new MusicStemsPreparationWindow(Window.GetWindow(view), l, token, true);
                if (dialog.ShowDialog() == true) return true;
                if (!dialog._standard) return null;
            }
        }
        return await EnsureAsync(view, l, token) ? false : null;
    }
    public static async Task<bool> EnsureAsync(FrameworkElement view, Func<string, string> l, CancellationToken token)
    {
        try { await MusicStemsCatalog.PrepareAsync(false, null, token); return true; }
        catch (OperationCanceledException) { return false; }
        catch (IOException) { return new MusicStemsPreparationWindow(Window.GetWindow(view), l, token).ShowDialog() == true; }
    }
}
