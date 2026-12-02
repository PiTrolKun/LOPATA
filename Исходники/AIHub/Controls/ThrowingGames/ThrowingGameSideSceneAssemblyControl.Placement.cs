using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideSceneAssemblyControl
{
    private readonly ThrowingGameLayout _layout;
    private readonly Action<ThrowingGameSideCollisionSettings> _changeSettings;
    private readonly WrapPanel _placementOptions = new();
    private Button _placementToggle = null!;
    private Button _resetPlacement = null!;
    private RadioButton _shovel = null!;
    private RadioButton _enemy = null!;
    private CheckBox _snapToFloor = null!;
    private readonly ComboBox _placementGap = new() { MinWidth = 222, Margin = new(0, 3, 10, 3), VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBoxItem _middleGap = new();
    private readonly ComboBoxItem _nearGap = new();
    private readonly ComboBoxItem _farGap = new();
    private readonly Slider _placementDepth = new()
    {
        Minimum = 1, Maximum = 100, SmallChange = 1, LargeChange = 10, TickFrequency = 1, IsSnapToTickEnabled = true,
        Width = 118, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 3, 10, 3)
    };
    private readonly TextBlock _depthValue = new() { VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 3, 14, 3) };
    private bool _updatingDepth;
    private bool _placementMode;

    private FrameworkElement CreatePlacementControls()
    {
        _placementToggle = CreateButton("Placement", (_, _) =>
        {
            _placementMode = !_placementMode;
            UpdateModes();
            UpdateText();
        });
        var group = Guid.NewGuid().ToString("N");
        _shovel = ObjectOption("PlaceShovel", group, true);
        _enemy = ObjectOption("PlaceEnemy", group, false);
        _snapToFloor = Toggle("SnapToFloor", _ => UpdateText(), true);
        _resetPlacement = CreateButton("ResetPlacement", (_, _) =>
            _changeSettings(_assembly.Data.Settings with { Placement = null }));
        _placementGap.SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        _depthValue.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _placementGap.Items.Add(_middleGap);
        _placementGap.Items.Add(_nearGap);
        _placementGap.Items.Add(_farGap);
        AutomationProperties.SetAutomationId(_placementGap, Prefix + "PlacementGap");
        AutomationProperties.SetAutomationId(_placementDepth, Prefix + "PlacementDepth");
        _placementGap.SelectionChanged += (_, _) => ChangePlacementDepth(GapDirection * .5);
        _placementDepth.ValueChanged += (_, _) => ChangePlacementDepth(GapDirection * _placementDepth.Value / 100);
        foreach (var control in new UIElement[] { _shovel, _enemy, _placementGap, _placementDepth, _depthValue, _snapToFloor, _resetPlacement })
            _placementOptions.Children.Add(control);
        _viewport.PlacementPicked += (x, y) => TryPlaceObject(x, y);
        _placementToggle.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(_placementToggle, Dock.Left);
        return new DockPanel { Children = { _placementToggle, _placementOptions } };
    }

    internal bool TryPlaceObject(double x, double y)
    {
        if (!_placementMode || x is not (>= 0 and <= 1) || y is not (>= 0 and <= 1)) return false;
        var point = new ThrowingGameImagePoint(x, y);
        if (_snapToFloor.IsChecked == true)
            point = ThrowingGameSideObjectPlacement.DropToGround(point, _assembly.Ground);

        var settings = _assembly.Data.Settings;
        var placement = settings.Placement ?? new ThrowingGameSideObjectPlacement();
        placement = _enemy.IsChecked == true ? placement with { Enemy = point } : placement with { Shovel = point };
        _changeSettings(settings with { Placement = placement });
        return true;
    }

    private void UpdateModes()
    {
        var pickingGround = _picker.Visibility == Visibility.Visible;
        var placing = _placementMode && !pickingGround;
        _placementToggle.IsEnabled = !pickingGround;
        _placementToggle.Content = T(placing ? "FinishPlacement" : "Placement");
        _placementOptions.Visibility = placing ? Visibility.Visible : Visibility.Collapsed;
        _snapToFloor.IsEnabled = _assembly.Ground is not null;
        _resetPlacement.IsEnabled = _assembly.Data.Settings.Placement is not null;

        _mark.IsEnabled = !placing;
        _resetGround.IsEnabled = !placing && _assembly.Data.Settings.Ground is not null;
        _floorEdges.IsEnabled = !pickingGround && _assembly.Ground is not null;
        _frontView.IsEnabled = _resetView.IsEnabled = !pickingGround;
        _conflicts.IsEnabled = !pickingGround;
        foreach (var layer in _planes) layer.IsEnabled = !pickingGround;
        _viewport.SetFrontView(_frontView.IsChecked == true);
        UpdatePlacementSelection();
    }

    private int GapDirection => ReferenceEquals(_placementGap.SelectedItem, _nearGap) ? 1
        : ReferenceEquals(_placementGap.SelectedItem, _farGap) ? -1 : 0;

    private void ChangePlacementDepth(double depth)
    {
        if (!_placementMode || _updatingDepth || (depth != 0 && _assembly.DepthInSceneWidths(depth) == 0)) return;
        var settings = _assembly.Data.Settings;
        var placement = settings.Placement ?? new ThrowingGameSideObjectPlacement();
        var updated = _enemy.IsChecked == true
            ? placement with { EnemyDepth = depth }
            : placement with { ShovelDepth = depth };
        if (updated != placement)
        {
            var empty = updated is { Shovel: null, Enemy: null, ShovelDepth: 0, EnemyDepth: 0 };
            _changeSettings(settings with { Placement = empty ? null : updated });
        }
    }

    private void UpdatePlacementSelection()
    {
        var placement = _assembly.Data.Settings.Placement;
        var shovelDepth = placement?.ShovelDepth ?? 0;
        var enemyDepth = placement?.EnemyDepth ?? 0;
        var selectedDepth = _enemy.IsChecked == true ? enemyDepth : shovelDepth;
        var placing = _placementMode && _picker.Visibility != Visibility.Visible;
        _updatingDepth = true;
        try
        {
            _nearGap.IsEnabled = _assembly.ForegroundDistance > 0;
            _farGap.IsEnabled = _assembly.BackgroundDistance > 0;
            _placementGap.SelectedItem = selectedDepth > 0 ? _nearGap : selectedDepth < 0 ? _farGap : _middleGap;
            _placementDepth.Value = Math.Abs(selectedDepth) * 100;
            _placementDepth.IsEnabled = _assembly.DepthInSceneWidths(selectedDepth) != 0;
            _placementDepth.Visibility = _depthValue.Visibility = selectedDepth == 0 ? Visibility.Collapsed : Visibility.Visible;
            _depthValue.Text = string.Format(CultureInfo.CurrentCulture, T("PlacementDepthValue"), Math.Abs(selectedDepth) * 100);
            AutomationProperties.SetName(_placementDepth, _depthValue.Text);
        }
        finally { _updatingDepth = false; }

        _viewport.SetPlacementPicking(placing, _assembly.DepthInSceneWidths(selectedDepth));
        var shovel = placement?.Shovel ?? ThrowingGameSideObjectPlacement.InCrop(_layout, _layout.ShovelX, _layout.ShovelY);
        var enemy = placement?.Enemy ?? ThrowingGameSideObjectPlacement.InCrop(_layout, _layout.EnemyX, _layout.EnemyY);
        _viewport.SetPlacementMarkers(shovel, enemy, placing && _enemy.IsChecked == true,
            _assembly.DepthInSceneWidths(shovelDepth), _assembly.DepthInSceneWidths(enemyDepth));
    }

    private void ConfigurePlacement()
    {
        _placementToggle.Content = T(_placementMode ? "FinishPlacement" : "Placement");
        _shovel.Content = T("PlaceShovel");
        _enemy.Content = T("PlaceEnemy");
        _snapToFloor.Content = T("SnapToFloor");
        _resetPlacement.Content = T("ResetPlacement");
        _middleGap.Content = T("PlacementMiddle");
        _nearGap.Content = T("PlacementNear");
        _farGap.Content = T("PlacementFar");
        AutomationProperties.SetName(_placementGap, T("PlacementGap"));
        UpdatePlacementSelection();
    }

    private string PlacementHint => _assembly.Ground is null ? "PlaceNoGroundHint"
        : _snapToFloor.IsChecked == true ? "PlaceSnapHint" : "PlaceFreeHint";

    private RadioButton ObjectOption(string key, string group, bool initial)
    {
        var option = new RadioButton
        {
            GroupName = group, IsChecked = initial, Margin = new(0, 3, 14, 3),
            VerticalAlignment = VerticalAlignment.Center
        };
        option.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(option, Prefix + key);
        option.Checked += (_, _) => UpdatePlacementSelection();
        return option;
    }
}
