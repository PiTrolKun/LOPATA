using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using CheckBox = System.Windows.Controls.CheckBox;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private readonly CheckBox _directionToggle = new()
    {
        VerticalAlignment = VerticalAlignment.Center, Margin = new(8, 2, 8, 2)
    };

    private bool IsNewDirection => IsDeno && _project.NewDirection == true;

    private void BuildDirectionToggle()
    {
        _directionToggle.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(_directionToggle, "SongClip.Direction.Toggle");
        ToolTipService.SetShowOnDisabled(_directionToggle, true);
        _directionToggle.Click += (_, _) =>
        {
            if (_directionToggle.IsEnabled && IsDeno && _project.CanChooseDirection)
            {
                var old = _project.NewDirection;
                _project.NewDirection = _directionToggle.IsChecked == true;
                if (!Checkpoint()) _project.NewDirection = old;
            }
            RefreshDirection();
        };
    }

    private void LockDirection()
    {
        if (_project.NewDirection.HasValue) _project.DirectionLocked = true;
        RefreshDirection();
    }

    private void RefreshDirection()
    {
        var name = _l("SongClip.Direction.Name");
        _directionToggle.Content = name;
        AutomationProperties.SetName(_directionToggle, name);
        _directionToggle.Visibility = _project.NewDirection.HasValue && _screenwriter is null
            ? Visibility.Visible : Visibility.Collapsed;
        _directionToggle.IsChecked = IsNewDirection;
        _directionToggle.IsEnabled = IsDeno && _screenwriterToggle.IsEnabled && _project.CanChooseDirection;
        _directionToggle.ToolTip = _l("SongClip.Direction." + (!IsDeno ? "Unsupported"
            : _project.CanChooseDirection ? "Hint" : "Locked"));
    }
}
