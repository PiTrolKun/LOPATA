using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Models;
using CheckBox = System.Windows.Controls.CheckBox;
using ContextMenu = System.Windows.Controls.ContextMenu;
using MenuItem = System.Windows.Controls.MenuItem;

namespace AIHub.Controls;

internal sealed class DenoQualityOptions : DockPanel
{
    private readonly CheckBox _toggle = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new(0, 0, 8, 0) };
    private readonly Func<string, string> _localize;
    private readonly Action<DenoQuality> _changed;
    private DenoQuality _value;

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

    internal void Refresh(DenoQuality value)
    {
        _value = value;
        _toggle.IsChecked = value != DenoQuality.None;
        _label.Text = _localize("DenoQuality.Title");
        ToolTip = _localize("DenoQuality.Hint");
        AutomationProperties.SetName(_toggle, _label.Text);
        AutomationProperties.SetHelpText(_toggle, (string)ToolTip);
    }

    private void OpenOptions(string id)
    {
        _toggle.IsChecked = _value != DenoQuality.None;
        var menu = new ContextMenu { PlacementTarget = _toggle, Placement = PlacementMode.Bottom };
        Add(DenoQuality.Primary, "Primary");
        Add(DenoQuality.Kandinsky, "Kandinsky");
        _toggle.ContextMenu = menu;
        menu.IsOpen = true;

        void Add(DenoQuality option, string key)
        {
            var item = new MenuItem { Header = _localize("DenoQuality." + key), IsCheckable = true,
                IsChecked = _value.HasFlag(option), StaysOpenOnClick = true };
            AutomationProperties.SetAutomationId(item, id + "." + key);
            item.Click += (_, _) =>
            {
                var next = item.IsChecked ? _value | option : _value & ~option;
                Refresh(next);
                _changed(next);
            };
            menu.Items.Add(item);
        }
    }
}
