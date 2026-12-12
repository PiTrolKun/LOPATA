using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.SongClip;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private readonly CheckBox _denoLipSync = new();
    private bool _changingLipSync;

    private CheckBox BuildDenoLipSync()
    {
        var label = _l("SongClip.LipSyncToggle");
        _denoLipSync.Content = label;
        _denoLipSync.Margin = new(0, 3, 5, 0);
        _denoLipSync.HorizontalAlignment = System.Windows.HorizontalAlignment.Right;
        _denoLipSync.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(_denoLipSync, "SongClip.LipSyncToggle");
        AutomationProperties.SetName(_denoLipSync, label);
        _denoLipSync.Checked += ChangeDenoLipSync;
        _denoLipSync.Unchecked += ChangeDenoLipSync;
        return _denoLipSync;
    }

    private void RefreshDenoLipSync()
    {
        var previous = _changingLipSync;
        _changingLipSync = true;
        try
        {
            var mode = _project.Settings.Deno?.LipSync ?? SongClipLipSync.Gentle;
            _denoLipSync.Visibility = IsDeno ? Visibility.Visible : Visibility.Collapsed;
            _denoLipSync.IsChecked = mode != SongClipLipSync.Gentle;
            var hint = _l("SongClip.LipSync." + SongClipDeno.LipSyncId(mode)) + " · " + _l("SongClip.LipSyncHint");
            _denoLipSync.ToolTip = hint;
            AutomationProperties.SetHelpText(_denoLipSync, hint);
        }
        finally { _changingLipSync = previous; }
    }

    private void ChangeDenoLipSync(object sender, RoutedEventArgs args)
    {
        if (_changingLipSync || _loading || _busy || OwnOperation || !IsDeno) return;
        var previous = _project.Settings.Deno;
        var selection = _denoLipSync.IsChecked == true ? ChooseDenoLipSync() : SongClipLipSync.Gentle;
        if (selection is { } mode)
        {
            _project.Settings.Deno = (previous ?? new()) with { LipSync = mode };
            if (!Checkpoint()) _project.Settings.Deno = previous;
        }
        RefreshDenoLipSync();
    }

    private SongClipLipSync? ChooseDenoLipSync()
    {
        if (Window.GetWindow(this) is not { } owner) return null;
        var dialog = SongClipScreenwriterUi.Dialog(owner, _l("SongClip.LipSyncToggle"), 500);
        AutomationProperties.SetAutomationId(dialog, "SongClip.LipSyncChoice");
        var panel = new StackPanel { Margin = new(18) };
        SongClipLipSync? selection = null;
        foreach (var mode in new[] { SongClipLipSync.Enhanced, SongClipLipSync.Maximum })
        {
            var key = "SongClip.LipSync." + SongClipDeno.LipSyncId(mode);
            var description = _l(key + ".Risk");
            var button = PromptDialogUi.Button(_l(key), () =>
            {
                selection = mode;
                dialog.DialogResult = true;
            });
            button.IsDefault = mode == SongClipLipSync.Enhanced;
            AutomationProperties.SetAutomationId(button, key);
            AutomationProperties.SetHelpText(button, description);
            panel.Children.Add(button);
            panel.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Margin = new(5, 0, 5, 12) });
        }
        var cancel = PromptDialogUi.Button(_l("Common.Cancel"), () => dialog.DialogResult = false);
        cancel.IsCancel = true;
        panel.Children.Add(cancel);
        dialog.Content = panel;
        return dialog.ShowDialog() == true ? selection : null;
    }
}
