using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideSceneAssemblyControl
{
    private readonly WrapPanel _repairPanel = new() { Visibility = Visibility.Collapsed, Margin = new(0, 3, 0, 3) };
    private readonly ComboBox _repairLayer = new() { MinWidth = 128, Margin = new(0, 3, 7, 3) };
    private readonly TextBlock _repairStatus = new() { Margin = new(3, 5, 0, 3), TextWrapping = TextWrapping.Wrap };
    private Button _repairStart = null!;
    private Button _repairApply = null!;
    private Button _repairDiscard = null!;
    private string? _repairFingerprint;
    private string? _repairStatusKey;
    private ThrowingGameSideRepairResult? _repairPreview;
    private bool[]? _repairPreviousVisibility;
    private Func<ThrowingGameSideRepairLayer, CancellationToken, Task<ThrowingGameSideRepairResult?>>? _generateRepair;
    private Func<ThrowingGameSideRepairResult, Task<string?>>? _applyRepair;
    private bool _repairBusy;

    private WrapPanel CreateRepairControls()
    {
        AutomationProperties.SetAutomationId(_repairLayer, Prefix + "RepairLayer");
        AutomationProperties.SetAutomationId(_repairStatus, Prefix + "RepairStatus");
        AutomationProperties.SetLiveSetting(_repairStatus, AutomationLiveSetting.Polite);
        _repairStatus.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _repairStart = CreateButton("Repair", async (_, _) => await GenerateRepairAsync());
        _repairApply = CreateButton("ApplyRepair", async (_, _) => await ApplyRepairAsync());
        _repairDiscard = CreateButton("DiscardRepair", (_, _) => DiscardRepair());
        foreach (var item in new UIElement[] { _repairLayer, _repairStart, _repairApply, _repairDiscard, _repairStatus })
            _repairPanel.Children.Add(item);
        return _repairPanel;
    }

    internal void EnableRepairs(string fingerprint, Func<ThrowingGameSideRepairLayer, CancellationToken, Task<ThrowingGameSideRepairResult?>> generate,
        Func<ThrowingGameSideRepairResult, Task<string?>> apply)
    {
        _repairFingerprint = fingerprint;
        _generateRepair = generate;
        _applyRepair = apply;
        _repairPanel.Visibility = Visibility.Visible;
        ConfigureRepairs();
    }

    internal bool PreviewSideRepair(ThrowingGameSideRepairResult preview)
    {
        if (preview.Fingerprint != _repairFingerprint || !File.Exists(preview.Path)) return false;
        if (_repairPreview?.Id == preview.Id) return true;
        _repairPreviousVisibility ??= _planes.Select(plane => plane.IsChecked == true).ToArray();
        _repairPreview = preview;
        _repairLayer.SelectedIndex = preview.Layer == ThrowingGameSideRepairLayer.Middle ? 0 : 1;
        for (var index = 0; index < _planes.Length; index++) _planes[index].IsChecked = index + 1 == (int)preview.Layer;
        ShowRepairs();
        SetRepairStatus("RepairPreview");
        RefreshRepairControls();
        return true;
    }

    private async Task GenerateRepairAsync()
    {
        if (_repairBusy || _repairPreview is not null || _generateRepair is not { } generate) return;
        var layer = _repairLayer.SelectedIndex == 1 ? ThrowingGameSideRepairLayer.Background : ThrowingGameSideRepairLayer.Middle;
        _repairBusy = true;
        SetRepairStatus("RepairWorking");
        RefreshRepairControls();
        try
        {
            var result = await generate(layer, ApplicationBackgroundOperations.ExitToken);
            if (result is null) SetRepairStatus("RepairNoHoles");
            else if (!PreviewSideRepair(result)) SetRepairStatus("RepairStale");
        }
        catch (BackgroundOperationWaitingException error) { SetRepairStatus(error.Message); }
        catch (BackgroundOperationFailedException error) { SetRepairStatus(error.Message); }
        catch (OperationCanceledException) { SetRepairStatus(null); }
        catch (Exception error) when (error is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Side scene repair: {0}", error.GetType().Name);
            SetRepairStatus("RepairFailed");
        }
        finally
        {
            _repairBusy = false;
            RefreshRepairControls();
        }
    }

    private async Task ApplyRepairAsync()
    {
        if (_repairBusy || _repairPreview is not { } preview || _applyRepair is not { } apply) return;
        _repairBusy = true;
        RefreshRepairControls();
        try
        {
            var saved = await apply(preview);
            if (saved is null) { SetRepairStatus("RepairStale"); return; }
            _repairPreview = null;
            RestoreRepairVisibility();
            _assembly = _assembly with { Repairs = _assembly.Repairs.With(preview.Layer, saved) };
            ShowRepairs();
            ThrowingGameSideRepairWork.MarkHandled(preview);
            SetRepairStatus("RepairSaved");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            SetRepairStatus("RepairFailed");
        }
        finally
        {
            _repairBusy = false;
            RefreshRepairControls();
        }
    }

    private void DiscardRepair()
    {
        if (_repairPreview is not { } preview) return;
        try { ThrowingGameSideRepairWork.MarkHandled(preview); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        _repairPreview = null;
        RestoreRepairVisibility();
        ShowRepairs();
        SetRepairStatus(null);
        RefreshRepairControls();
    }

    private void ShowRepairs()
    {
        var frame = _repairPreview is { } preview
            ? _assembly with { Repairs = _assembly.Repairs.With(preview.Layer, preview.Path) }
            : _assembly;
        _viewport.SetScene(_frame, frame);
    }

    private void RestoreRepairVisibility()
    {
        if (_repairPreviousVisibility is not { } previous) return;
        for (var index = 0; index < _planes.Length; index++) _planes[index].IsChecked = previous[index];
        _repairPreviousVisibility = null;
    }

    private void ConfigureRepairs()
    {
        var index = Math.Max(0, _repairLayer.SelectedIndex);
        _repairLayer.ItemsSource = new[] { T("Middle"), T("Background") };
        _repairLayer.SelectedIndex = index;
        AutomationProperties.SetName(_repairLayer, T("RepairLayer"));
        _repairStart.Content = T("Repair");
        _repairApply.Content = T("ApplyRepair");
        _repairDiscard.Content = T("DiscardRepair");
        SetRepairStatus(_repairStatusKey);
        RefreshRepairControls();
    }

    private void RefreshRepairControls()
    {
        _repairStart.IsEnabled = _repairLayer.IsEnabled = !_repairBusy && _repairPreview is null;
        _repairApply.IsEnabled = _repairDiscard.IsEnabled = !_repairBusy && _repairPreview is not null;
    }

    private void SetRepairStatus(string? key)
    {
        _repairStatusKey = key;
        _repairStatus.Text = key is null ? "" : key.Contains('.') ? _localize(key) : T(key);
    }
}
