using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services.ProfessionalImages;
using Binding = System.Windows.Data.Binding;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using ShapePath = System.Windows.Shapes.Path;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private static readonly Geometry LayerEye = CreateEye(false);
    private static readonly Geometry LayerEyeHidden = CreateEye(true);

    private sealed record LayerRow(ProfessionalImageLayer Layer, string Title, Thickness Indent, bool Expanded,
        bool IsVisible, string VisibilityStatus)
    {
        public Visibility Expander => Layer.IsGroup ? Visibility.Visible : Visibility.Hidden;
        public string Arrow => Expanded ? "▾" : "▸";
        public string Symbol => Layer.IsGroup ? "" : Layer.Vector is not null ? "◇" : "▧";
        public Geometry VisibilityIcon => IsVisible ? LayerEye : LayerEyeHidden;
        public string Details => Title + "\n" + VisibilityStatus;
    }

    private readonly CheckBox _withoutBackground = new();
    private readonly ListBox _layerList = new() { SelectionMode = System.Windows.Controls.SelectionMode.Extended, AllowDrop = true };
    private readonly HashSet<string> _collapsedLayers = new(StringComparer.Ordinal);
    private Button _layerImport = null!, _layerUp = null!, _layerDown = null!, _layerGroup = null!, _layerUngroup = null!, _layerVisibility = null!;
    private ProfessionalImageVersion? _layerVersion;
    private bool _layersEditable, _refreshingLayerList;

    private void ConfigureLayers()
    {
        _withoutBackground.Content = T("WithoutBackground");
        _withoutBackground.ToolTip = T("WithoutBackgroundHint");
        ToolTipService.SetShowOnDisabled(_withoutBackground, true);
        AutomationProperties.SetName(_withoutBackground, T("WithoutBackground"));
        AutomationProperties.SetHelpText(_withoutBackground, T("WithoutBackgroundHint"));
        AutomationProperties.SetAutomationId(_withoutBackground, "ProfessionalImage.WithoutBackground");
        _withoutBackground.Checked += (_, _) => UpdateToolCaption();
        _withoutBackground.Unchecked += (_, _) => UpdateToolCaption();
        _layerImport = ButtonFor("LayerImport", ImportLayer);
        _layerUp = ButtonFor("LayerUp", () => NudgeLayers(-1));
        _layerDown = ButtonFor("LayerDown", () => NudgeLayers(1));
        _layerGroup = ButtonFor("LayerGroupCommand", GroupLayers);
        _layerUngroup = ButtonFor("LayerUngroup", () =>
        {
            var selected = SelectedLayerIds();
            ChangeLayerLayout(layers => ProfessionalImageLayerTree.Ungroup(layers, selected));
        });
        _layerVisibility = ButtonFor("LayerVisibility", ToggleLayerVisibility);

        AutomationProperties.SetName(_layerList, T("Layers"));
        AutomationProperties.SetHelpText(_layerList, T("LayersHint"));
        _layerList.ToolTip = T("LayersHint");
        ConfigureLayerRows();
        AttachListCommandMenu(_layerList, "LayerItems", _layerUp, _layerDown, _layerGroup, _layerUngroup, _layerVisibility);
        _layerList.SelectionChanged += (_, _) =>
        {
            if (_refreshingLayerList) return;
            UpdateLayerButtons();
            DrawLayerMoveOutline();
        };
        ConfigureLayerDrag();
    }

    private void AddLayerPanel(StackPanel right)
    {
        right.Children.Add(GroupLabel("Layers"));
        right.Children.Add(ListStyle(_layerList, 310, "LayerItems"));
        right.Children.Add(Row(_layerImport, _layerUp, _layerDown, _layerVisibility, _layerGroup, _layerUngroup));
    }

    private void UpdateLayerPanel(bool canEdit, ProfessionalImageVersion? version)
    {
        _layersEditable = canEdit;
        if (!ReferenceEquals(version, _layerVersion))
        {
            _layerVersion = version;
            PopulateLayerRows(SelectedLayerIds());
        }
        UpdateLayerButtons();
    }

    private void PopulateLayerRows(IReadOnlySet<string> selected)
    {
        _refreshingLayerList = true;
        try
        {
            _layerList.SelectedItems.Clear();
            _layerList.ItemsSource = _layerVersion is { } version
                ? Rows(ProfessionalImageStore.LayersFor(version), 0, parentVisible: true).ToArray()
                : null;
            foreach (var row in _layerList.Items.OfType<LayerRow>())
                if (selected.Contains(row.Layer.Id)) _layerList.SelectedItems.Add(row);
        }
        finally { _refreshingLayerList = false; }

        IEnumerable<LayerRow> Rows(IReadOnlyList<ProfessionalImageLayer> layers, int depth, bool parentVisible)
        {
            foreach (var layer in layers)
            {
                var visible = parentVisible && layer.Visible;
                var expanded = layer.IsGroup && !_collapsedLayers.Contains(layer.Id);
                var status = !parentVisible && layer.Visible ? "LayerHiddenByGroupStatus"
                    : visible ? "LayerVisibleStatus" : "LayerHiddenStatus";
                yield return new(layer, layer.Name, new(Math.Min(64, depth * 10), 0, 0, 0), expanded, visible, T(status));
                if (expanded)
                    foreach (var child in Rows(layer.Children!, depth + 1, visible))
                        yield return child;
            }
        }
    }

    private HashSet<string> SelectedLayerIds() =>
        _layerList.SelectedItems.OfType<LayerRow>().Select(row => row.Layer.Id).ToHashSet(StringComparer.Ordinal);

    private void UpdateLayerButtons()
    {
        var selected = SelectedLayerIds();
        var layers = _layerVersion is { } version ? ProfessionalImageStore.LayersFor(version) : [];
        _layerImport.IsEnabled = _layersEditable;
        _layerGroup.IsEnabled = _layersEditable && ProfessionalImageLayerTree.CanGroup(layers, selected);
        _layerUngroup.IsEnabled = _layersEditable && _layerList.SelectedItems.OfType<LayerRow>().Any(row => row.Layer.IsGroup);
        _layerVisibility.IsEnabled = _layersEditable && selected.Count > 0;
        _layerUp.IsEnabled = _layersEditable && ProfessionalImageLayerTree.Adjacent(layers, selected, -1) is not null;
        _layerDown.IsEnabled = _layersEditable && ProfessionalImageLayerTree.Adjacent(layers, selected, 1) is not null;
    }

    private void ImportLayer() => RunUiAsync(() => ImportAsync(asLayer: true));

    private void GroupLayers()
    {
        var selected = SelectedLayerIds();
        var id = Guid.NewGuid().ToString("N");
        ChangeLayerLayout(layers => ProfessionalImageLayerTree.Group(layers, selected, id, T("LayerGroupName")), [id]);
    }

    private void ToggleLayerVisibility()
    {
        var selected = SelectedLayerIds();
        var show = _layerList.SelectedItems.OfType<LayerRow>().Any(row => !row.Layer.Visible);
        ChangeLayerLayout(layers => ProfessionalImageLayerTree.SetVisibility(layers, selected, show));
    }

    private void NudgeLayers(int direction)
    {
        var selected = SelectedLayerIds();
        ChangeLayerLayout(layers => ProfessionalImageLayerTree.Adjacent(layers, selected, direction) is { } target
            ? ProfessionalImageLayerTree.Move(layers, selected, target,
                direction < 0 ? ProfessionalImageLayerDrop.Before : ProfessionalImageLayerDrop.After)
            : layers);
    }

    private void ChangeLayerLayout(Func<IReadOnlyList<ProfessionalImageLayer>, IReadOnlyList<ProfessionalImageLayer>> change,
        IEnumerable<string>? selection = null)
    {
        if (!_layersEditable || _project is not { CurrentVersion: { } before } project) return;
        var ids = selection?.ToHashSet(StringComparer.Ordinal) ?? SelectedLayerIds();
        if (ReferenceEquals(_store.ChangeLayers(project, change), before)) return;
        ShowAccepted();
        SelectLayerRows(ids);
    }

    private void SelectLayerRows(IEnumerable<string> ids)
    {
        PopulateLayerRows(ids.ToHashSet(StringComparer.Ordinal));
        UpdateLayerButtons();
    }

    private void ConfigureLayerRows()
    {
        var expander = new FrameworkElementFactory(typeof(Button));
        expander.SetBinding(ContentControl.ContentProperty, new Binding(nameof(LayerRow.Arrow)));
        expander.SetBinding(VisibilityProperty, new Binding(nameof(LayerRow.Expander)));
        expander.SetValue(WidthProperty, 23d);
        expander.SetValue(MinHeightProperty, 20d);
        expander.SetValue(System.Windows.Controls.Control.PaddingProperty, new Thickness(0));
        expander.SetValue(MarginProperty, new Thickness(0, 0, 4, 0));
        expander.SetValue(AutomationProperties.NameProperty, T("LayerExpand"));
        expander.SetValue(DockPanel.DockProperty, Dock.Left);
        expander.AddHandler(Button.ClickEvent, new RoutedEventHandler((sender, _) =>
        {
            if (sender is not Button { DataContext: LayerRow row }) return;
            if (!_collapsedLayers.Add(row.Layer.Id)) _collapsedLayers.Remove(row.Layer.Id);
            SelectLayerRows(SelectedLayerIds());
        }));

        var symbol = new FrameworkElementFactory(typeof(TextBlock));
        symbol.SetBinding(TextBlock.TextProperty, new Binding(nameof(LayerRow.Symbol)));
        symbol.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        symbol.SetValue(DockPanel.DockProperty, Dock.Left);
        symbol.SetValue(MarginProperty, new Thickness(0, 0, 4, 0));
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(LayerRow.Title)));
        name.SetBinding(ToolTipProperty, new Binding(nameof(LayerRow.Details)));
        name.SetValue(TextBlock.TextWrappingProperty, TextWrapping.NoWrap);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var row = new FrameworkElementFactory(typeof(DockPanel));
        row.SetBinding(MarginProperty, new Binding(nameof(LayerRow.Indent)));
        var eye = new FrameworkElementFactory(typeof(ShapePath));
        eye.SetBinding(ShapePath.DataProperty, new Binding(nameof(LayerRow.VisibilityIcon)));
        eye.SetBinding(ToolTipProperty, new Binding(nameof(LayerRow.VisibilityStatus)));
        eye.SetValue(WidthProperty, 16d);
        eye.SetValue(HeightProperty, 16d);
        eye.SetValue(MarginProperty, new Thickness(0, 0, 6, 0));
        eye.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        eye.SetValue(DockPanel.DockProperty, Dock.Left);
        eye.SetValue(ShapePath.StretchProperty, Stretch.Uniform);
        eye.SetValue(ShapePath.StrokeThicknessProperty, 1.5);
        eye.SetValue(ShapePath.StrokeStartLineCapProperty, PenLineCap.Round);
        eye.SetValue(ShapePath.StrokeEndLineCapProperty, PenLineCap.Round);
        eye.SetValue(ShapePath.FillProperty, System.Windows.Media.Brushes.Transparent);
        eye.SetValue(AutomationProperties.AutomationIdProperty, "ProfessionalImage.LayerEye");
        var eyeStyle = new Style(typeof(ShapePath));
        eyeStyle.Setters.Add(new Setter(ShapePath.StrokeProperty, new DynamicResourceExtension("TextSecondaryBrush")));
        var shown = new DataTrigger { Binding = new Binding(nameof(LayerRow.IsVisible)), Value = true };
        shown.Setters.Add(new Setter(ShapePath.StrokeProperty, new DynamicResourceExtension("AccentBrush")));
        eyeStyle.Triggers.Add(shown);
        eye.SetValue(StyleProperty, eyeStyle);
        row.AppendChild(eye);
        row.AppendChild(expander);
        row.AppendChild(symbol);
        row.AppendChild(name);
        _layerList.ItemTemplate = new DataTemplate { VisualTree = row };
        var style = new Style(typeof(ListBoxItem), (Style)FindResource("SettingsListBoxItemStyle"));
        style.Setters.Add(new Setter(AutomationProperties.NameProperty, new Binding(nameof(LayerRow.Title))));
        style.Setters.Add(new Setter(AutomationProperties.HelpTextProperty, new Binding(nameof(LayerRow.VisibilityStatus))));
        _layerList.ItemContainerStyle = style;
    }

    private static Geometry CreateEye(bool hidden)
    {
        var geometry = Geometry.Parse("M2,8 Q6,2 10,2 Q14,2 18,8 Q14,14 10,14 Q6,14 2,8 Z " +
            "M10,5 A3,3 0 1 1 10,11 A3,3 0 1 1 10,5 Z" + (hidden ? " M1,1 L19,15" : ""));
        geometry.Freeze();
        return geometry;
    }

    private static DrawingBrush AlphaBackdrop()
    {
        var tile = new DrawingGroup();
        var light = new SolidColorBrush(System.Windows.Media.Color.FromRgb(231, 233, 238));
        var dark = new SolidColorBrush(System.Windows.Media.Color.FromRgb(191, 196, 206));
        tile.Children.Add(new GeometryDrawing(light, null, new RectangleGeometry(new Rect(0, 0, 32, 32))));
        tile.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(0, 0, 16, 16))));
        tile.Children.Add(new GeometryDrawing(dark, null, new RectangleGeometry(new Rect(16, 16, 16, 16))));
        var brush = new DrawingBrush(tile) { TileMode = TileMode.Tile, Viewport = new(0, 0, 32, 32), ViewportUnits = BrushMappingMode.Absolute };
        brush.Freeze();
        return brush;
    }
}
