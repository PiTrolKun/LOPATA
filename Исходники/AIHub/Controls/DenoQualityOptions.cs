using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Controls;

internal sealed class DenoQualityOptions : DockPanel
{
    private readonly CheckBox _toggle = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 8, 0) };
    private readonly Func<string, string> _localize;
    private readonly Action<DenoQuality> _changed;
    private DenoQuality _value;
    private bool _supportsPerformer;

    internal DenoQualityOptions(Func<string, string> localize, string id, Action<DenoQuality> changed)
    {
        _localize = localize;
        _changed = changed;
        Margin = new(4);
        SetDock(_toggle, Dock.Right);
        AutomationProperties.SetAutomationId(_toggle, id);
        Children.Add(_toggle);
        Children.Add(_label);
        _toggle.Click += (_, _) => OpenOptions(id);
        Refresh(DenoQuality.None);
    }

    internal void Refresh(DenoQuality value, bool supportsPerformer = true)
    {
        _value = value;
        _supportsPerformer = supportsPerformer;
        _toggle.IsChecked = value != DenoQuality.None;
        _label.Text = _localize("DenoQuality.Title");
        ToolTip = _localize("DenoQuality.Hint");
        AutomationProperties.SetName(_toggle, _label.Text);
        AutomationProperties.SetHelpText(_toggle, (string)ToolTip);
    }

    private void OpenOptions(string id)
    {
        _toggle.IsChecked = _value != DenoQuality.None;
        if (Window.GetWindow(this) is not { } owner) return;
        var dialog = new DenoQualityWindow(_localize, id, _value, _supportsPerformer) { Owner = owner };
        if (dialog.ShowDialog() != true || dialog.Value == _value) return;
        Refresh(dialog.Value, _supportsPerformer);
        _changed(dialog.Value);
    }
}
