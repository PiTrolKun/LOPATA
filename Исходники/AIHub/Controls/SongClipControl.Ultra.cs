using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private string? _ultraVerifiedRoot;
    private SongClipProject? _ultraPendingCheck;
    private TaskCompletionSource? _ultraChecking;
    private bool IsUltra => SongClipUltraSwitch.Active(_project);
    private bool UltraReady => IsUltra && SongClipUltraSwitch.Supported(_project.Settings.Deno)
        && _ultraVerifiedRoot is not null && string.Equals(_root, _ultraVerifiedRoot, StringComparison.OrdinalIgnoreCase);

    // Check once per explicit open. LoadFields also runs on reference edits, song import and completion.
    private void QueueUltraCheck()
    {
        _ultraVerifiedRoot = null;
        _ultraPendingCheck = IsUltra ? _project : null;
        RefreshActions();
        if (IsVisible) Dispatcher.BeginInvoke(CheckVisibleUltra);
    }

    private void CheckVisibleUltra()
    {
        if (!IsVisible || _busy || !IsUltra || _ultraPendingCheck != _project) return;
        _ultraPendingCheck = null;
        _ = PrepareUltraAsync(enter: false);
    }

    private async Task ToggleUltraAsync()
    {
        var enable = _ultraToggle.IsChecked == true;
        _ultraToggle.IsChecked = IsUltra;
        if (_busy || _loading || _openingScreenwriter || OwnOperation || ScriptOperation is not null
            || enable == IsUltra || !Checkpoint()) return;
        if (enable) await PrepareUltraAsync(enter: true);
        else
        {
            try
            {
                var useDeno = SongClipUltraSwitch.IncompatibleReturn(_project) && !_project.CanChooseDirection;
                if (useDeno && System.Windows.MessageBox.Show(Window.GetWindow(this),
                        _l("SongClip.Direction.ReturnDeno"), _l("SongClip.Direction.Name"),
                        MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
                    return;
                CommitUltraSwitch(null, useDeno);
                _ultraVerifiedRoot = null;
                _ultraPendingCheck = null;
                if (!SongClipVariantCatalog.IsRetiredModel(_project.Model, _project.Settings.Motion.Mode))
                    _status.Text = _stage = "";
            }
            catch (Exception error) { _status.Text = FormatEngineFailure(error); }
        }
    }

    private void CommitUltraSwitch(SongClipDenoSettings? selected, bool useDeno = false)
    {
        var prior = (_project.Model, _project.Settings, _project.LegacyModel, _project.LegacySettings, _project.UltraSettings, _project.NewDirection);
        try
        {
            if (selected is null) SongClipUltraSwitch.Leave(_project, useDeno);
            else SongClipUltraSwitch.Enter(_project, selected);
            _store.SaveDraft(_project);
        }
        catch
        {
            (_project.Model, _project.Settings, _project.LegacyModel, _project.LegacySettings, _project.UltraSettings, _project.NewDirection) = prior;
            throw;
        }
        LoadFields();
    }

    private async Task PrepareUltraAsync(bool enter)
    {
        if (_busy || _openingScreenwriter || enter == IsUltra || Window.GetWindow(this) is not { } owner) return;
        var project = _project;
        var root = _root;
        var connections = _connections;
        _ultraPendingCheck = null;
        _ultraVerifiedRoot = null;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        var checking = _ultraChecking = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _cancel = cancel;
        _busy = true;
        try
        {
            SetInputs(false);
            RefreshActions();
            var selected = enter ? SongClipUltraSwitch.Selection(project, OutputSize.Orientation < 0) : project.Settings.Deno;
            if (!SongClipUltraSwitch.Supported(selected)) { _status.Text = _l("SongClip.Ultra.Unknown"); return; }
            if (!Path.IsPathFullyQualified(root)) { _status.Text = _l("Generation.StorageRequired"); return; }
            _status.Text = _l("SongClip.Ultra.Checking");
            using var audit = ComponentAudit.CaptureOperation();
            var token = cancel.Token;
            var cards = SongClipUltraComponents.Cards(root);
            if (SongClipAutomaticPreparation.NeedsDownload(cards)
                && !OfferUltraDownload(owner, cards, root, connections)) return;
            try { await SongClipUltraComponents.VerifyCardsAsync(cards, connections, token); }
            catch (SongClipUltraComponents.Damaged damaged)
            {
                token.ThrowIfCancellationRequested();
                if (project != _project || root != _root || !IsVisible || !OfferUltraDownload(owner, cards, root, connections, damaged)) return;
                await SongClipUltraComponents.VerifyCardsAsync(cards, connections, token);
            }
            await VerifyUltraDeviceAsync(token);
            token.ThrowIfCancellationRequested();
            if (project != _project || root != _root) return;
            if (enter)
            {
                if (project.UltraSettings is null && OutputSize.Orientation == 0)
                {
                    if (ChooseUltraOrientation(owner) is not bool portrait) { _status.Text = _l("SongClip.Canceled"); return; }
                    selected = SongClipUltraSwitch.Selection(project, portrait);
                }
                CommitUltraSwitch(selected!);
            }
            _ultraVerifiedRoot = root;
            _status.Text = _l("SongClip.ComponentsReady");
        }
        catch (OperationCanceledException) { _status.Text = _l("SongClip.Canceled"); }
        catch (Exception error)
        {
            ComponentAuditFailures.Report(error);
            _status.Text = FormatEngineFailure(error);
        }
        finally
        {
            _busy = false;
            _cancel = null;
            checking.TrySetResult();
            _ultraChecking = null;
            SetInputs(true);
            RefreshActions();
            if (_ultraPendingCheck is not null) _ = Dispatcher.BeginInvoke(CheckVisibleUltra);
        }
    }

    // Use H3's licensed, audited CUDA probe without importing any model weights.
    // The generation worker still checks the accelerated attention backend at launch.
    private static async Task VerifyUltraDeviceAsync(CancellationToken token)
    {
        try
        {
            var runtime = await ManagedPythonRuntime.ResolveAsync("cuda", token, requireReliableGpuProbe: true, requireGpu: true);
            if (!runtime.Device.StartsWith("cuda:", StringComparison.Ordinal)
                || runtime.Entry.Id is not (HardwareRuntimeCatalog.PythonCudaId or HardwareRuntimeCatalog.PythonCuda128Id))
                throw new IOException("SongClip.DenoGpuRequired");
        }
        catch (ManagedPythonGpuProbeFailedException error) { throw new IOException("SongClip.GpuProbeFailed", error); }
        catch (PythonHardwareProbeException error) { throw new IOException("SongClip.DenoGpuRequired", error); }
    }

    private bool? ChooseUltraOrientation(Window owner)
    {
        bool? result = null;
        var window = SongClipScreenwriterUi.Dialog(owner, SongClipUltra.Title, 420);
        AutomationProperties.SetAutomationId(window, "SongClip.Ultra.Orientation");
        var panel = new StackPanel { Margin = new(18) };
        panel.Children.Add(Label("Ultra.ChooseAspect"));
        foreach (var portrait in new[] { false, true })
        {
            var button = PromptDialogUi.Button(portrait ? "9:16" : "16:9", () =>
            {
                result = portrait;
                window.DialogResult = true;
            });
            panel.Children.Add(button);
        }
        panel.Children.Add(PromptDialogUi.Button(_l("Common.Cancel"), window.Close));
        window.Content = panel;
        window.ShowDialog();
        return result;
    }
}
