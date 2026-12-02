using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideSceneAssemblyControl : UserControl
{
    private const string Prefix = "ThrowingGames.SideAssembly.";
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 4) };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 8) };
    private readonly ThrowingGameSideSceneViewport _viewport = new();
    private readonly GroundPicker _picker;
    private readonly BitmapSource _frame;
    private readonly Func<ThrowingGameSideGround?, Task<bool>> _changeGround;
    private readonly Button _mark;
    private readonly Button _resetGround;
    private readonly Button _resetView;
    private readonly CheckBox _frontView;
    private readonly CheckBox _conflicts;
    private readonly CheckBox[] _planes;
    private readonly CheckBox _floorEdges;
    private Func<string, string> _localize;
    private ThrowingGameSideSceneAssembly _assembly;
    private string? _groundMessage;

    internal ThrowingGameSideSceneAssemblyControl(Func<string, string> localize, BitmapSource frame,
        ThrowingGameSideSceneAssembly assembly, ThrowingGameLayout layout,
        Func<ThrowingGameSideGround?, Task<bool>> changeGround, Action<ThrowingGameSideCollisionSettings> changeSettings)
    {
        _localize = localize;
        _frame = frame;
        _assembly = assembly;
        _layout = layout;
        _changeSettings = changeSettings;
        _changeGround = changeGround;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        _picker = new GroundPicker(frame) { Visibility = Visibility.Collapsed };
        _picker.LinePicked += async ground => await ApplyGroundAsync(ground);
        _picker.PickRejected += () =>
        {
            _groundMessage = "GroundInvalid";
            UpdateText();
        };
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        AutomationProperties.SetAutomationId(_status, Prefix + "Status");
        AutomationProperties.SetAutomationId(_viewport, Prefix + "Viewport");
        AutomationProperties.SetAutomationId(_picker, Prefix + "GroundCanvas");
        AutomationProperties.SetLiveSetting(_hint, AutomationLiveSetting.Polite);
        _title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        _frontView = Toggle("Front", _viewport.SetFrontView);
        _conflicts = Toggle("Conflicts", _viewport.SetConflictOverlay);
        _planes = [
            Toggle("Foreground", visible => _viewport.SetPlaneVisibility(1, visible), true),
            Toggle("Middle", visible => _viewport.SetPlaneVisibility(2, visible), true),
            Toggle("Background", visible => _viewport.SetPlaneVisibility(3, visible), true)];
        _resetView = CreateButton("ResetView", (_, _) =>
        {
            _frontView.IsChecked = false;
            _viewport.ResetView();
        });
        _mark = CreateButton("MarkGround", (_, _) => SetPicking(_picker.Visibility != Visibility.Visible));
        _resetGround = CreateButton("ResetGround", async (_, _) => await ApplyGroundAsync(null));
        _floorEdges = Toggle("FloorEdges", enabled =>
        {
            var settings = _assembly.Data.Settings;
            if (settings.CloseFloorEdges != enabled) _changeSettings(settings with { CloseFloorEdges = enabled });
        });
        var placement = CreatePlacementControls();

        var viewControls = new WrapPanel();
        foreach (var plane in _planes) viewControls.Children.Add(plane);
        foreach (var control in new UIElement[] { _conflicts, _frontView, _resetView, _mark, _resetGround, _floorEdges })
            viewControls.Children.Add(control);
        var views = new Grid { ClipToBounds = true, MinHeight = 210 };
        views.Children.Add(_viewport);
        views.Children.Add(_picker);
        var frameBorder = new Border { Child = views, BorderThickness = new(1), CornerRadius = new(7) };
        frameBorder.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        frameBorder.SetResourceReference(Border.BackgroundProperty, "PanelBrush");

        var panel = new DockPanel();
        foreach (var control in new UIElement[] { _title, _status, viewControls, placement, CreateRepairControls(), _hint })
        {
            DockPanel.SetDock(control, Dock.Top);
            panel.Children.Add(control);
        }
        panel.Children.Add(frameBorder);
        Content = panel;
        SetAssembly(assembly);
        Configure(localize);
    }

    internal void SetAssembly(ThrowingGameSideSceneAssembly assembly)
    {
        _assembly = assembly;
        ShowRepairs();
        _picker.SetGround(assembly.Ground);
        _floorEdges.IsChecked = assembly.Data.Settings.CloseFloorEdges;
        UpdateModes();
        UpdateText();
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        foreach (var toggle in new[] { _conflicts, _frontView, _floorEdges }.Concat(_planes))
            toggle.Content = _localize(AutomationProperties.GetAutomationId(toggle));
        _title.Text = T("Title");
        AutomationProperties.SetName(this, _title.Text);
        AutomationProperties.SetName(_viewport, _title.Text);
        AutomationProperties.SetName(_picker, T("MarkGround"));
        _resetView.Content = T("ResetView");
        _resetGround.Content = T("ResetGround");
        _floorEdges.ToolTip = T("FloorEdgesHint");
        ConfigurePlacement();
        ConfigureRepairs();
        UpdateText();
    }

    private void SetPicking(bool picking)
    {
        _groundMessage = null;
        _picker.ClearPending();
        _picker.Visibility = picking ? Visibility.Visible : Visibility.Collapsed;
        _viewport.Visibility = picking ? Visibility.Hidden : Visibility.Visible;
        UpdateModes();
        UpdateText();
    }

    private async Task ApplyGroundAsync(ThrowingGameSideGround? ground)
    {
        if (await _changeGround(ground)) SetPicking(false);
        else
        {
            _groundMessage = "GroundFailed";
            UpdateText();
        }
    }

    private void UpdateText()
    {
        var picking = _picker.Visibility == Visibility.Visible;
        var depth = T(_assembly.UsesDepth ? "SavedDepth" : "NoDepth");
        var support = T(_assembly.Data.Settings.Ground is not null ? "GroundManual"
            : _assembly.Ground is not null ? "GroundEstimated" : "GroundMissing");
        var conflicts = string.Format(CultureInfo.CurrentCulture, T("ConflictCount"), _assembly.ConflictCount);
        _status.Text = $"{depth}  {support}  {conflicts}";
        _hint.Text = T(picking ? _groundMessage ?? "GroundHint"
            : _placementMode ? PlacementHint : _groundMessage ?? "OrbitHint");
        _mark.Content = T(picking ? "CancelGround" : "MarkGround");
    }

    private string T(string key) => _localize(Prefix + key);

    private static CheckBox Toggle(string key, Action<bool> set, bool initial = false)
    {
        var control = new CheckBox { IsChecked = initial, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 3, 14, 3) };
        control.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(control, Prefix + key);
        control.Checked += (_, _) => set(true);
        control.Unchecked += (_, _) => set(false);
        return control;
    }

    private static Button CreateButton(string key, RoutedEventHandler action)
    {
        var control = new Button { Padding = new(10, 4, 10, 4), Margin = new(0, 3, 8, 3) };
        control.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(control, Prefix + key);
        control.Click += action;
        return control;
    }

    private sealed class GroundPicker(BitmapSource frame) : FrameworkElement
    {
        private static readonly Pen Outline = new(Brushes.Black, 5);
        private static readonly Pen GroundLine = new(Brushes.PaleGreen, 2.5);
        private Point? _first;
        private ThrowingGameSideGround? _ground;

        internal event Action<ThrowingGameSideGround>? LinePicked;
        internal event Action? PickRejected;

        internal void SetGround(ThrowingGameSideGround? ground)
        {
            _ground = ground;
            InvalidateVisual();
        }

        internal void ClearPending()
        {
            _first = null;
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            var bounds = GetImageBounds();
            if (bounds.IsEmpty) return;
            drawing.DrawImage(frame, bounds);
            if (_ground is { } ground)
            {
                var start = ToScreen(new(ground.X1, ground.Y1), bounds);
                var end = ToScreen(new(ground.X2, ground.Y2), bounds);
                drawing.DrawLine(Outline, start, end);
                drawing.DrawLine(GroundLine, start, end);
                drawing.DrawEllipse(Brushes.PaleGreen, null, start, 4, 4);
                drawing.DrawEllipse(Brushes.PaleGreen, null, end, 4, 4);
            }
            if (_first is { } first)
                drawing.DrawEllipse(Brushes.Gold, Outline, ToScreen(first, bounds), 5, 5);
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            var bounds = GetImageBounds();
            var point = e.GetPosition(this);
            if (!bounds.Contains(point)) return;
            e.Handled = true;
            Pick((point.X - bounds.Left) / bounds.Width, (point.Y - bounds.Top) / bounds.Height);
        }

        private void Pick(double u, double v)
        {
            var selected = new Point(u, v);
            if (_first is { } first)
            {
                var (left, right) = first.X <= selected.X ? (first, selected) : (selected, first);
                var ground = new ThrowingGameSideGround(left.X, left.Y, right.X, right.Y);
                if (!ground.IsValid)
                {
                    PickRejected?.Invoke();
                    return;
                }
                ClearPending();
                LinePicked?.Invoke(ground);
            }
            else
            {
                _first = selected;
                InvalidateVisual();
            }
        }

        private Rect GetImageBounds()
        {
            if (ActualWidth <= 0 || ActualHeight <= 0) return Rect.Empty;
            var scale = Math.Min(ActualWidth / frame.PixelWidth, ActualHeight / frame.PixelHeight);
            var width = frame.PixelWidth * scale;
            var height = frame.PixelHeight * scale;
            return new Rect((ActualWidth - width) / 2, (ActualHeight - height) / 2, width, height);
        }

        private static Point ToScreen(Point point, Rect bounds) =>
            new(bounds.Left + point.X * bounds.Width, bounds.Top + point.Y * bounds.Height);
    }
}
