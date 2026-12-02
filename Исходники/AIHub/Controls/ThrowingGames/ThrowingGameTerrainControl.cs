using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Point = System.Windows.Point;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameTerrainControl : UserControl
{
    private const string Prefix = "ThrowingGames.Terrain.";
    private const double MinimumReferencePixels = 2;
    private static readonly double[] ScalePresets = [0, .01, .05, 1, 10, 100];

    private enum MapView { Height, Distance, Original }

    private readonly Grid _workspace = new();
    private readonly Border _mapFrame;
    private readonly StackPanel _profilePane;
    private readonly TextBlock _title = Text("TextPrimaryBrush", heading: true);
    private readonly TextBlock _scaleTitle = Text("TextPrimaryBrush");
    private readonly TextBlock _profileTitle = Text("TextPrimaryBrush", heading: true);
    private readonly TextBlock _status = Text("TextSecondaryBrush");
    private readonly TextBlock _mapNote = Text("TextSecondaryBrush");
    private readonly TextBlock _outcome = Text("TextPrimaryBrush");
    private readonly TextBlock _approximate = Text("TextSecondaryBrush");
    private readonly ComboBox _scalePicker = new() { MinWidth = 112, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly Button _scaleLine = ButtonFor("ScaleLine");
    private readonly Button _run = ButtonFor("Run", primary: true);
    private readonly RadioButton _height = RadioFor("Height", "TerrainMap");
    private readonly RadioButton _distance = RadioFor("Distance", "TerrainMap");
    private readonly RadioButton _original = RadioFor("Original", "TerrainMap");
    private readonly RadioButton _low = RadioFor("Low", "TerrainTrajectory");
    private readonly RadioButton _high = RadioFor("High", "TerrainTrajectory");
    private readonly TerrainMapPreview _map = new();
    private readonly TerrainProfile _profile = new() { Height = 240 };
    private readonly WrapPanel _trajectoryControls;
    private Func<string, string> _localize;
    private ThrowingGameTerrainResult? _result;
    private ThrowingGameTerrainScale? _scale;
    private BitmapSource? _heightMap;
    private ThrowingGameTerrainSummary? _collisionSummary;
    private BitmapSource? _distanceMap;
    private MapView _currentView = MapView.Original;
    private int _trial;
    private bool _updatingScale;
    private bool _busy;
    private bool _drawing;
    private Point? _first;
    private Point? _pointer;
    private string? _statusKey;
    private object? _statusValue;

    internal ThrowingGameTerrainControl(Func<string, string> localize, Func<ThrowingGameTerrainScale?, Task> run)
    {
        _localize = localize;
        AutomationProperties.SetAutomationId(this, Prefix + "Workspace");
        AutomationProperties.SetAutomationId(_scalePicker, Prefix + "Scale");
        AutomationProperties.SetAutomationId(_status, Prefix + "Status");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_map, Prefix + "Map");
        AutomationProperties.SetAutomationId(_profile, Prefix + "SideProfile");

        _scalePicker.SelectionChanged += (_, _) => ChangeScale();
        _scaleLine.Click += (_, _) => BeginScaleLine();
        _run.Click += async (_, _) =>
        {
            if (SelectedScale > 0 && _scale is null)
            {
                ShowStatus("ScaleNeeded");
                return;
            }

            await run(_scale);
        };
        _map.MouseLeftButtonDown += SetReferencePoint;
        _map.MouseMove += TrackReferencePoint;
        _map.PreviewKeyDown += CancelReferenceLine;
        _height.Checked += (_, _) => SetView(MapView.Height);
        _distance.Checked += (_, _) => SetView(MapView.Distance);
        _original.Checked += (_, _) => SetView(MapView.Original);
        _low.Checked += (_, _) => SelectTrial(0);
        _high.Checked += (_, _) => SelectTrial(1);
        _original.IsChecked = true;
        _low.IsChecked = true;

        _scaleTitle.VerticalAlignment = VerticalAlignment.Center;
        _scaleTitle.Margin = new Thickness(0, 4, 6, 4);
        _scalePicker.Margin = new Thickness(0, 3, 6, 3);
        _status.Margin = new Thickness(0, 7, 0, 6);

        _mapFrame = Frame(_map);
        _mapFrame.MinHeight = 275;
        _trajectoryControls = Row(_low, _high);
        _profilePane = new StackPanel();
        _profilePane.Children.Add(_profileTitle);
        _profilePane.Children.Add(Frame(_profile));
        _profilePane.Children.Add(_trajectoryControls);
        _profilePane.Children.Add(_outcome);
        _profilePane.Children.Add(_mapNote);
        _profilePane.Children.Add(_approximate);
        _workspace.RowDefinitions.Add(new() { Height = new GridLength(1, GridUnitType.Star) });
        _workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        _workspace.ColumnDefinitions.Add(new() { Width = new GridLength(1.2, GridUnitType.Star) });
        _workspace.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
        _workspace.Children.Add(_mapFrame);
        _workspace.Children.Add(_profilePane);
        SetWorkspaceLayout(stacked: false);
        SizeChanged += (_, _) => SetWorkspaceLayout(stacked: ActualWidth < 650);

        var root = new DockPanel { LastChildFill = true };
        AddTop(root, _title);
        AddTop(root, Row(_scaleTitle, _scalePicker, _scaleLine, _run));
        AddTop(root, Row(_height, _distance, _original));
        AddTop(root, _status);
        root.Children.Add(_workspace);
        Content = new ScrollViewer
        {
            Content = root,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalContentAlignment = HorizontalAlignment.Stretch
        };
        Configure(localize);
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _title.Text = T("Title");
        _scaleTitle.Text = T("Scale");
        _scaleLine.Content = T("ScaleLine");
        _run.Content = T("Run");
        _height.Content = T("Height");
        _distance.Content = T("Distance");
        _original.Content = T("Original");
        _low.Content = T("Low");
        _high.Content = T("High");
        AutomationProperties.SetName(_scalePicker, _scaleTitle.Text);
        AutomationProperties.SetName(_map, T("Map"));
        AutomationProperties.SetName(_profile, T("SideProfile"));
        FillScalePresets(SelectedScale);
        ShowStatus(_statusKey, _statusValue);
        UpdatePresentation();
    }

    internal void SetSource(BitmapSource image, ThrowingGameLayout layout)
    {
        _map.SetSource(image, layout);
        UpdatePresentation();
    }

    internal void SetResult(ThrowingGameTerrainResult result, BitmapSource height, BitmapSource distance,
        ThrowingGameTerrainSummary? collision = null)
    {
        _result = result;
        _collisionSummary = collision;
        _heightMap = height;
        _distanceMap = distance;
        _scale = result.Scale;
        _map.SetCrop(result.Summary.Crop, result.Summary.SourceWidth, result.Summary.SourceHeight);
        FillScalePresets(_scale?.Meters ?? 0);
        EndScaleLine();
        _height.IsChecked = true;
        SelectTrial(0);
        _low.IsChecked = true;
        ShowStatus(result.Scale is not null && !result.Summary.Metric ? "ReferenceUnavailable" : "Ready");
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        if (busy) EndScaleLine();
        UpdatePresentation();
    }

    internal void ShowStatus(string? key, object? value = null)
    {
        _statusKey = key;
        _statusValue = value;
        _status.Text = key is null ? string.Empty : value is null ? T(key) : Format(key, value);
        _status.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private string T(string key) => _localize(Prefix + key);

    private string Format(string key, object value) => string.Format(CultureInfo.CurrentCulture, T(key), value);

    private string FormatValue(double value, bool metric)
    {
        if (!metric) return Format("RelativeValue", value.ToString("0.##", CultureInfo.CurrentCulture));
        var centimeters = Math.Abs(value) < 1;
        var number = centimeters ? value * 100 : value;
        return Format(centimeters ? "Cm" : "Meter", number.ToString("0.##", CultureInfo.CurrentCulture));
    }

    private double SelectedScale => _scalePicker.SelectedIndex is var index && index >= 0 ? ScalePresets[index] : 0;

    private void FillScalePresets(double selected)
    {
        _updatingScale = true;
        _scalePicker.ItemsSource = ScalePresets.Select(value => value == 0 ? T("NoScale")
            : value < 1 ? Format("Cm", value * 100) : Format("Meter", value)).ToArray();
        _scalePicker.SelectedIndex = Math.Max(0, Array.IndexOf(ScalePresets, selected));
        _updatingScale = false;
    }

    private void ChangeScale()
    {
        if (_updatingScale) return;
        if (SelectedScale == 0)
        {
            _scale = null;
            EndScaleLine();
            ShowStatus(_result is null ? null : "ScaleChanged");
        }
        else if (_scale is { } existing)
        {
            _scale = existing with { Meters = SelectedScale };
            if (_result is not null) ShowStatus("ScaleChanged");
        }
        else BeginScaleLine();
        UpdatePresentation();
    }

    private void BeginScaleLine()
    {
        if (_busy || !_map.HasSource || SelectedScale <= 0) return;
        _first = _pointer = null;
        _drawing = true;
        _original.IsChecked = true;
        _map.Focus();
        ShowStatus("ScaleHint");
        UpdatePresentation();
    }

    private void EndScaleLine()
    {
        _drawing = false;
        _first = _pointer = null;
        UpdatePresentation();
    }

    private void SetReferencePoint(object sender, MouseButtonEventArgs args)
    {
        if (!_drawing || (Keyboard.Modifiers & ModifierKeys.Control) != 0 ||
            _map.ToSource(args.GetPosition(_map)) is not { } point) return;
        args.Handled = true;
        if (_first is not { } first)
        {
            _first = _pointer = point;
            UpdatePresentation();
            return;
        }

        if ((_map.ToMap(first) - _map.ToMap(point)).Length < MinimumReferencePixels)
        {
            ShowStatus("ShortScaleLine");
            return;
        }

        _scale = new(first.X, first.Y, point.X, point.Y, SelectedScale);
        EndScaleLine();
        ShowStatus(_result is null ? null : "ScaleChanged");
    }

    private void TrackReferencePoint(object sender, System.Windows.Input.MouseEventArgs args)
    {
        if (!_drawing || _first is null) return;
        _pointer = _map.ToSource(args.GetPosition(_map));
        _map.SetReference(_first, _pointer);
    }

    private void CancelReferenceLine(object sender, KeyEventArgs args)
    {
        if (!_drawing || args.Key != Key.Escape) return;
        args.Handled = true;
        EndScaleLine();
        ShowStatus(_scale is null ? "ScaleNeeded" : _result is null ? null : "ScaleChanged");
    }

    private void SetView(MapView view)
    {
        _currentView = view;
        UpdatePresentation();
    }

    private void SelectTrial(int trial)
    {
        _trial = trial;
        UpdatePresentation();
    }

    private void UpdatePresentation()
    {
        // Radio events also run while the control is being constructed.
        if (_trajectoryControls is null) return;
        var distance = _currentView == MapView.Distance;
        var summary = distance ? _result?.Summary : _collisionSummary ?? _result?.Summary;
        var hasProfile = (distance ? summary?.DistanceProfile : summary?.Profile)?.Any(value => value.HasValue) == true;
        var hasTrials = !distance && hasProfile && summary?.Outcomes.Any(outcome => outcome.Clearance.HasValue) == true;
        _scalePicker.IsEnabled = !_busy && _map.HasSource;
        _scaleLine.IsEnabled = _scalePicker.IsEnabled && SelectedScale > 0;
        _run.IsEnabled = !_busy && _map.HasSource && !_drawing;
        _height.IsEnabled = _distance.IsEnabled = !_drawing && summary is not null;
        _map.Cursor = _drawing ? System.Windows.Input.Cursors.Cross : null;
        _map.SetMap(_currentView switch { MapView.Height => _heightMap, MapView.Distance => _distanceMap, _ => null });
        _map.SetReference(_drawing ? _first : _scale is { } line ? new Point(line.X1, line.Y1) : null,
            _drawing ? _pointer : _scale is { } reference ? new Point(reference.X2, reference.Y2) : null);

        _profileTitle.Text = T(distance ? "CameraDistanceProfile" : "SideProfile");
        _profile.SetData(summary, distance, _trial, T("Start"), T("Target"), FormatValue);
        _trajectoryControls.Visibility = hasTrials ? Visibility.Visible : Visibility.Collapsed;
        _low.IsEnabled = hasTrials;
        _high.IsEnabled = hasTrials && summary?.Outcomes.Length > 1;
        _outcome.Text = summary is null ? string.Empty : !hasProfile ? T("ProfileUnavailable") : string.Empty;
        if (hasTrials && summary is not null && _trial < summary.Outcomes.Length)
        {
            var outcome = summary.Outcomes[_trial];
            _outcome.Text = T(outcome.Contact ? "Contact" : "Clear");
            if (!outcome.Contact && outcome.Clearance is double clearance)
                _outcome.Text += " · " + Format("Clearance", FormatValue(clearance, summary.Metric));
        }

        _mapNote.Text = summary is null ? string.Empty : string.Join(" ", TerrainNotes(summary));
        _approximate.Text = summary is null ? string.Empty : T("Approximate");
    }

    private IEnumerable<string> TerrainNotes(ThrowingGameTerrainSummary summary)
    {
        if (!summary.Metric) yield return T("RelativeUnits");
        if (_currentView == MapView.Height && summary.ContourInterval > 0)
            yield return Format("Contour", FormatValue(summary.ContourInterval, summary.Metric));
        if (summary.SkyFraction > 0) yield return T("Sky");
        if (summary.EstimatedElevation is { } elevation)
            yield return Format("EstimatedAngle", elevation.ToString("0.#", CultureInfo.CurrentCulture));
    }

    private void SetWorkspaceLayout(bool stacked)
    {
        _workspace.ColumnDefinitions[1].Width = stacked ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(_profilePane, stacked ? 0 : 1);
        Grid.SetRow(_profilePane, stacked ? 1 : 0);
        _profilePane.Margin = stacked ? new Thickness(0, 12, 0, 0) : new Thickness(15, 0, 0, 0);
        _mapFrame.Height = stacked ? 360 : 460;
    }

    private static Border Frame(UIElement child)
    {
        var border = new Border { Child = child, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7) };
        border.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        border.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        return border;
    }

    private static TextBlock Text(string brush, bool heading = false)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
        text.SetResourceReference(TextBlock.ForegroundProperty, brush);
        if (heading)
        {
            text.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
            text.FontWeight = FontWeights.SemiBold;
        }
        return text;
    }

    private static Button ButtonFor(string key, bool primary = false)
    {
        var button = new Button { Margin = new Thickness(0, 3, 6, 3) };
        AutomationProperties.SetAutomationId(button, Prefix + key);
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        return button;
    }

    private static RadioButton RadioFor(string key, string group)
    {
        var button = new RadioButton { GroupName = group, Margin = new Thickness(0, 6, 14, 6) };
        AutomationProperties.SetAutomationId(button, Prefix + key);
        button.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        return button;
    }

    private static WrapPanel Row(params UIElement[] controls)
    {
        var panel = new WrapPanel();
        foreach (var item in controls) panel.Children.Add(item);
        return panel;
    }

    private static void AddTop(DockPanel panel, UIElement content)
    {
        DockPanel.SetDock(content, Dock.Top);
        panel.Children.Add(content);
    }
}
