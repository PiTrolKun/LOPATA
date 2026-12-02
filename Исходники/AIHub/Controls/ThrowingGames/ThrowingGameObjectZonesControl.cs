using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameObjectZonesControl : UserControl
{
    private const string Prefix = "ThrowingGames.ObjectZones.";
    private const double CloseRadius = .02;
    private const int MaximumVertices = 128;
    private readonly ThrowingGameObjectZonesViewport _viewport = new() { MinHeight = 216 };
    private readonly List<ThrowingGameZonePoint> _draft = [];
    private readonly ComboBox _purpose = Choice("Purpose");
    private readonly ComboBox _shape = Choice("Shape");
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _status = Note("Status");
    private readonly TextBlock _hint = Note("Hint");
    private readonly Button _close;
    private readonly Button _undoPoint;
    private readonly Button _cancelDraft;
    private readonly Button _removeZone;
    private readonly Button _resetView;
    private Func<string, string> _localize;
    private string? _problem;

    internal ThrowingGameObjectZonesControl(Func<string, string> localize, ThrowingGameObjectZones initial)
    {
        _localize = localize;
        Zones = initial;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        AutomationProperties.SetAutomationId(_viewport, Prefix + "Viewport");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        foreach (var _ in Enum.GetValues<ThrowingGameZonePurpose>()) _purpose.Items.Add(new ComboBoxItem());
        foreach (var _ in Enum.GetValues<ThrowingGameZoneShape>()) _shape.Items.Add(new ComboBoxItem());
        _purpose.SelectedIndex = 0;
        _shape.SelectedIndex = 0;
        _close = CreateButton("CloseContour", () => { CommitDraft(); Refresh(); });
        _undoPoint = CreateButton("UndoPoint", () =>
        {
            if (_draft.Count == 0) return;
            _draft.RemoveAt(_draft.Count - 1);
            _problem = null;
            Refresh();
        });
        _cancelDraft = CreateButton("CancelContour", () =>
        {
            _draft.Clear();
            _problem = null;
            Refresh();
        });
        _removeZone = CreateButton("RemoveZone", () => { SetZones(Zones.Remove(Purpose)); Refresh(); });
        _resetView = CreateButton("ResetView", _viewport.ResetView);
        _purpose.SelectionChanged += (_, _) => ToolChanged();
        _shape.SelectionChanged += (_, _) => ToolChanged();
        _viewport.PointPicked += point => TryPickPoint(point);

        var commands = new WrapPanel { Margin = new Thickness(0, 4, 0, 3) };
        foreach (var item in new UIElement[] { _purpose, _shape, _close, _undoPoint, _cancelDraft, _removeZone, _resetView })
            commands.Children.Add(item);
        var frame = new Border { Child = _viewport, BorderThickness = new Thickness(1), CornerRadius = new(7), ClipToBounds = true };
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        var root = new DockPanel();
        foreach (var item in new UIElement[] { _title, _status, commands, _hint })
        {
            DockPanel.SetDock(item, Dock.Top);
            root.Children.Add(item);
        }
        root.Children.Add(frame);
        Content = root;
        Configure(localize);
    }

    internal event Action? Changed;
    internal event Action? CompletionChanged;
    internal ThrowingGameObjectZones Zones { get; private set; }
    internal bool CanAdvance => _viewport.HasSupport && Zones.IsComplete && _draft.Count == 0;
    private ThrowingGameZonePurpose Purpose => (ThrowingGameZonePurpose)_purpose.SelectedIndex;
    private ThrowingGameZoneShape Shape => (ThrowingGameZoneShape)_shape.SelectedIndex;

    internal void SetTop(ThrowingGameCollisionMesh mesh, Matrix3D sceneToLevel, ThrowingGameLayout? layout = null)
    {
        _viewport.SetTop(mesh, sceneToLevel, layout);
        Refresh();
    }

    internal void SetSide(BitmapSource frame, ThrowingGameSideSceneAssembly assembly, ThrowingGameLayout? layout = null)
    {
        _viewport.SetSide(frame, assembly, layout);
        Refresh();
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _title.Text = T("Title");
        AutomationProperties.SetName(this, _title.Text);
        AutomationProperties.SetName(_viewport, _title.Text);
        AutomationProperties.SetName(_purpose, T("Purpose"));
        AutomationProperties.SetName(_shape, T("Shape"));
        foreach (var purpose in Enum.GetValues<ThrowingGameZonePurpose>())
            ((ComboBoxItem)_purpose.Items[(int)purpose]).Content = T(purpose.ToString());
        foreach (var shape in Enum.GetValues<ThrowingGameZoneShape>())
            ((ComboBoxItem)_shape.Items[(int)shape]).Content = T(shape.ToString());
        foreach (var button in new[] { _close, _undoPoint, _cancelDraft, _removeZone, _resetView })
            button.Content = _localize(AutomationProperties.GetAutomationId(button));
        Refresh();
    }

    internal bool TryPickPoint(ThrowingGameZonePoint point)
    {
        if (!_viewport.HasSupport || point.X is not (>= 0 and <= 1) || point.Z is not (>= 0 and <= 1)) return false;
        _problem = null;
        if (Shape == ThrowingGameZoneShape.Polygon)
        {
            if (_draft.Count >= 3 && IsNearStart(point))
            {
                var accepted = CommitDraft();
                Refresh();
                return accepted;
            }
            if (_draft.Count >= MaximumVertices)
            {
                _problem = "VertexLimit";
                Refresh();
                return false;
            }
            _draft.Add(point);
            Refresh();
            return true;
        }

        _draft.Add(point);
        var ready = _draft.Count == 2;
        var success = !ready || CommitDraft();
        if (!success) _draft.RemoveAt(1);
        Refresh();
        return success;
    }

    private bool CommitDraft()
    {
        if (!ThrowingGameObjectZone.TryCreate(Purpose, Shape, _draft, _viewport.WidthToDepth, out var zone) || zone is null)
        {
            _problem = "InvalidFigure";
            return false;
        }
        _draft.Clear();
        SetZones(Zones.WithZone(zone));
        return true;
    }

    private void SetZones(ThrowingGameObjectZones zones)
    {
        Zones = zones;
        _problem = null;
        Changed?.Invoke();
    }

    private bool IsNearStart(ThrowingGameZonePoint point)
    {
        var dx = point.X - _draft[0].X;
        var dz = point.Z - _draft[0].Z;
        return dx * dx + dz * dz <= CloseRadius * CloseRadius;
    }

    private void ToolChanged()
    {
        _problem = null;
        Refresh();
    }

    private void Refresh()
    {
        var hasSupport = _viewport.HasSupport;
        var editing = _draft.Count != 0;
        var polygon = Shape == ThrowingGameZoneShape.Polygon;
        _purpose.IsEnabled = _shape.IsEnabled = hasSupport && !editing;
        _close.Visibility = polygon ? Visibility.Visible : Visibility.Collapsed;
        _close.IsEnabled = hasSupport && _draft.Count >= 3;
        _undoPoint.IsEnabled = _cancelDraft.IsEnabled = editing;
        _removeZone.IsEnabled = !editing && Zones.Zones.Any(zone => zone.Purpose == Purpose);
        _resetView.IsEnabled = hasSupport;
        _status.Text = T(!hasSupport ? "NoSupport" : _problem ?? (editing ? "Unfinished" : Zones.IsComplete ? "Ready" : "Required"));
        _hint.Text = !hasSupport ? string.Empty : T(polygon ? "PolygonHint" : Shape == ThrowingGameZoneShape.Circle ? "CircleHint" : "CornersHint");
        _viewport.SetZones(Zones, Purpose, _draft);
        CompletionChanged?.Invoke();
    }

    private string T(string key) => _localize(Prefix + key);

    private static ComboBox Choice(string id)
    {
        var item = new ComboBox { MinWidth = 154, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 3, 10, 3) };
        item.SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        AutomationProperties.SetAutomationId(item, Prefix + id);
        return item;
    }

    private static TextBlock Note(string id)
    {
        var item = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 3, 0, 5) };
        item.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(item, Prefix + id);
        return item;
    }

    private static Button CreateButton(string key, Action click)
    {
        var button = new Button { Padding = new(10, 4, 10, 4), Margin = new(0, 3, 8, 3) };
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(button, Prefix + key);
        button.Click += (_, _) => click();
        return button;
    }
}
