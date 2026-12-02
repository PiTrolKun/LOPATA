using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AIHub.Services.ThrowingGames;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGamePerspectiveControl : UserControl
{
    private readonly bool _hasHorizon;
    private readonly BitmapSource _original;
    private readonly ThrowingGameTiltDial _dial;
    private readonly Image _image = new() { Stretch = Stretch.Uniform };
    private readonly Canvas _guides = new() { Background = Brushes.Transparent, ClipToBounds = true };
    private readonly ToggleButton _showOriginal = new() { Padding = new Thickness(12, 5, 12, 5) };
    private readonly TextBlock _angle = new() { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _hint = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
    private readonly TextBlock _title = new() { FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _variantLabel = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _variants = new() { MinHeight = 30, Margin = new Thickness(0, 4, 0, 0) };
    private readonly Button _mark = CreateButton("MarkHorizon");
    private readonly Button _reset = CreateButton("Reset");
    private readonly Button _apply = CreateButton("ApplyManual", primary: true);
    private readonly Button _generate = CreateButton("Generate");
    private readonly Button _acceptAi = CreateButton("ApplyAi", primary: true);
    private readonly Button _returnToManual = CreateButton("BackToManual");
    private readonly List<ThrowingGameImagePoint> _points = [];
    private readonly DispatcherTimer _previewTimer;
    private IReadOnlyList<ThrowingGamePerspectiveVariant> _choices = [];
    private Func<string, string> _localize;
    private string _active = ThrowingGameProjects.OriginalPerspective;
    private BitmapSource _preview;
    private BitmapSource? _liveModel;
    private ThrowingGamePerspectiveResult? _candidate;
    private ThrowingGamePerspectiveVariant? _accepted;
    private ThrowingGameHorizon? _horizon;
    private bool _marking;
    private bool _invalidMarks;
    private bool _updating;
    private bool _busy;
    private bool _canGenerate;

    internal ThrowingGamePerspectiveControl(Func<string, string> localize, BitmapSource original, bool hasHorizon,
        bool canGenerate)
    {
        _localize = localize;
        _original = _preview = original;
        _hasHorizon = hasHorizon;
        _canGenerate = canGenerate;
        _dial = new ThrowingGameTiltDial(hasHorizon);
        ApplyThemeResources();
        _previewTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(35) };
        _previewTimer.Tick += (_, _) => RenderManualPreview();
        Unloaded += (_, _) => { if (_previewTimer.IsEnabled) RenderManualPreview(); };
        _dial.TiltChanged += DialMoved;
        _showOriginal.Checked += (_, _) => Display();
        _showOriginal.Unchecked += (_, _) => Display();
        _guides.SizeChanged += (_, _) => DisplayGuides();
        _guides.MouseLeftButtonDown += MarkPoint;
        _mark.Click += (_, _) => ToggleHorizon();
        _reset.Click += (_, _) => _dial.SetTilt(default);
        _apply.Click += (_, _) =>
        {
            if (CanApplyManual) ManualRequested?.Invoke(_dial.Tilt, _horizon);
        };
        _generate.Click += (_, _) =>
        {
            if (_generate.IsEnabled) ModelRequested?.Invoke(_dial.Tilt);
        };
        _acceptAi.Click += (_, _) =>
        {
            if (!_busy && _candidate is { } result) CandidateAccepted?.Invoke(result);
        };
        _returnToManual.Click += (_, _) => DialMoved();
        _variants.SelectionChanged += (_, _) =>
        {
            _variants.ToolTip = (_variants.SelectedItem as ComboBoxItem)?.ToolTip;
            if (!_updating && !_busy && _variants.SelectedItem is ComboBoxItem { Tag: string id } && id != _active)
                VariantSelected?.Invoke(id);
        };
        foreach (var (element, id) in new (DependencyObject, string)[]
        {
            (this, "Editor"), (_dial, "Dial"), (_angle, "Angle"), (_image, "Preview"), (_guides, "HorizonPoints"),
            (_showOriginal, "ShowOriginal"), (_variants, "Variants")
        })
            SetId(element, id);
        Content = Build();
        Configure(localize);
        Display();
    }

    internal event Action<ThrowingGameTilt, ThrowingGameHorizon?>? ManualRequested;
    internal event Action<ThrowingGameTilt>? ModelRequested;
    internal event Action<ThrowingGamePerspectiveResult>? CandidateAccepted;
    internal event Action<string>? VariantSelected;
    internal event Action? TiltAcceptanceChanged;

    internal bool RequiresAcceptedAi => _dial.Tilt.RequiresAi
        && !(_accepted is { FromAi: true } accepted && accepted.Tilt == _dial.Tilt);

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _title.Text = Text("Title");
        _variantLabel.Text = Text("Variants");
        _showOriginal.Content = Text("ShowOriginal");
        _reset.Content = Text("Reset");
        _apply.Content = Text("ApplyManual");
        _generate.Content = Text("Generate");
        _acceptAi.Content = Text("ApplyAi");
        _returnToManual.Content = Text("BackToManual");
        _dial.ToolTip = Text("Dial");
        AutomationProperties.SetName(_dial, Text("Dial"));
        AutomationProperties.SetName(_image, Text("Preview"));
        AutomationProperties.SetLabeledBy(_variants, _variantLabel);
        WriteChoices();
        UpdateControls();
    }

    internal void ShowAccepted(IReadOnlyList<ThrowingGamePerspectiveVariant> choices, string id, BitmapSource image)
    {
        _previewTimer.Stop();
        _choices = choices;
        _active = id;
        var choice = choices.Single(item => item.Id == id);
        _accepted = choice;
        _horizon = _hasHorizon ? choice.Horizon : null;
        _marking = _invalidMarks = false;
        _points.Clear();
        _candidate = null;
        _preview = image;
        _updating = true;
        _dial.SetTilt(choice.Tilt);
        _updating = false;
        _showOriginal.IsChecked = false;
        WriteChoices();
        Display();
        UpdateControls();
    }

    internal void ShowCandidate(ThrowingGamePerspectiveResult result, BitmapSource image)
    {
        _previewTimer.Stop();
        _candidate = result;
        _preview = image;
        _marking = false;
        _updating = true;
        _dial.SetTilt(result.Tilt);
        _updating = false;
        _showOriginal.IsChecked = false;
        Display();
        UpdateControls();
    }

    internal void ShowModelPreview(BitmapSource? image)
    {
        _liveModel = image;
        Display();
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        UpdateControls();
    }

    internal void RestoreVariantSelection() => WriteChoices();

    private FrameworkElement Build()
    {
        var body = new Grid { MaxWidth = 1440, Margin = new Thickness(12, 0, 12, 0) };
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition());
        _title.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        _title.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        _title.Margin = new Thickness(0, 0, 0, 12);
        body.Children.Add(_title);
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(270) });
        Grid.SetRow(row, 1);
        body.Children.Add(row);

        var picture = new Grid();
        picture.Children.Add(_image);
        picture.Children.Add(_guides);
        var previewPanel = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        _showOriginal.HorizontalAlignment = HorizontalAlignment.Left;
        _showOriginal.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_showOriginal, Dock.Top);
        previewPanel.Children.Add(_showOriginal);
        var frame = new Border { Child = picture, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6) };
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        previewPanel.Children.Add(frame);
        row.Children.Add(previewPanel);

        var actions = new StackPanel();
        actions.Children.Add(_variantLabel);
        actions.Children.Add(_variants);
        actions.Children.Add(_dial);
        _angle.Margin = new Thickness(0, 0, 0, 5);
        actions.Children.Add(_angle);
        var aids = new WrapPanel { Orientation = Orientation.Horizontal };
        if (_hasHorizon) aids.Children.Add(_mark);
        aids.Children.Add(_reset);
        actions.Children.Add(aids);
        actions.Children.Add(_hint);
        actions.Children.Add(_apply);
        actions.Children.Add(_generate);
        actions.Children.Add(_acceptAi);
        actions.Children.Add(_returnToManual);
        var controls = new ScrollViewer
        {
            Content = actions, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetColumn(controls, 1);
        row.Children.Add(controls);
        return body;
    }

    private void DialMoved()
    {
        if (_updating) return;
        _candidate = null;
        if (!_marking) _showOriginal.IsChecked = false;
        if (!_previewTimer.IsEnabled) _previewTimer.Start();
        UpdateControls();
    }

    private void RenderManualPreview()
    {
        _previewTimer.Stop();
        _preview = _hasHorizon && _horizon is null
            ? _original : ThrowingGamePerspectiveRaster.Render(_original, _dial.Tilt, CancellationToken.None, _horizon);
        Display();
    }

    private void ToggleHorizon()
    {
        if (_busy) return;
        _marking = !_marking;
        _invalidMarks = false;
        _points.Clear();
        if (_marking) _showOriginal.IsChecked = true;
        DisplayGuides();
        UpdateControls();
    }

    private void MarkPoint(object sender, MouseButtonEventArgs e) => e.Handled = MarkHorizonPoint(e.GetPosition(_guides));

    internal bool MarkHorizonPoint(Point point)
    {
        var bounds = OriginalBounds();
        if (!_marking || _busy || bounds.IsEmpty || !bounds.Contains(point)) return false;
        _invalidMarks = false;
        _points.Add(new((point.X - bounds.X) / bounds.Width, (point.Y - bounds.Y) / bounds.Height));
        if (_points.Count == 3)
        {
            var horizon = new ThrowingGameHorizon(_points[0], _points[1], _points[2]);
            if (horizon.IsValid)
            {
                _horizon = horizon;
                _marking = false;
                _candidate = null;
                RenderManualPreview();
            }
            else _invalidMarks = true;
            _points.Clear();
        }
        DisplayGuides();
        UpdateControls();
        return true;
    }

    private Rect OriginalBounds()
    {
        if (_guides.ActualWidth <= 0 || _guides.ActualHeight <= 0) return Rect.Empty;
        var scale = Math.Min(_guides.ActualWidth / _original.PixelWidth, _guides.ActualHeight / _original.PixelHeight);
        var width = _original.PixelWidth * scale;
        var height = _original.PixelHeight * scale;
        return new((_guides.ActualWidth - width) / 2, (_guides.ActualHeight - height) / 2, width, height);
    }

    private void Display()
    {
        _image.Source = _showOriginal.IsChecked == true ? _original : _liveModel ?? _preview;
        DisplayGuides();
    }

    private void DisplayGuides()
    {
        _guides.Children.Clear();
        _guides.IsHitTestVisible = _marking && !_busy;
        if (_showOriginal.IsChecked != true || OriginalBounds() is not { IsEmpty: false } bounds) return;
        if (!_marking && _horizon is { } line)
        {
            var (slope, centerY) = line.Fit();
            _guides.Children.Add(new Line
            {
                X1 = bounds.Left, X2 = bounds.Right, Y1 = bounds.Y + bounds.Height * (centerY - slope * .5),
                Y2 = bounds.Y + bounds.Height * (centerY + slope * .5), Stroke = Brushes.MediumSpringGreen,
                StrokeThickness = 2, Clip = new RectangleGeometry(bounds)
            });
        }
        var visiblePoints = _marking ? _points.ToArray() : _horizon is { } saved
            ? new[] { saved.First, saved.Second, saved.Third } : [];
        foreach (var point in visiblePoints)
        {
            var marker = new Ellipse { Width = 10, Height = 10, Fill = Brushes.MediumSpringGreen, Stroke = Brushes.Black };
            Canvas.SetLeft(marker, bounds.X + bounds.Width * point.X - 5);
            Canvas.SetTop(marker, bounds.Y + bounds.Height * point.Y - 5);
            _guides.Children.Add(marker);
        }
    }

    private void WriteChoices()
    {
        _updating = true;
        _variants.Items.Clear();
        foreach (var item in _choices)
        {
            var label = item.Id == ThrowingGameProjects.OriginalPerspective ? Text("Original")
                : string.Format(CultureInfo.CurrentCulture, Text(item.FromAi ? "AiVariant" : "ManualVariant"),
                    FormatTilt(item.Tilt));
            var entry = new ComboBoxItem { Content = label, ContentTemplate = _variants.ItemTemplate, Tag = item.Id, ToolTip = label };
            _variants.Items.Add(entry);
            if (item.Id == _active) _variants.SelectedItem = entry;
        }
        _updating = false;
    }

    private bool CanApplyManual => !_busy && !_marking && _candidate is null
        && _dial.Tilt.Degrees >= .05 && !_dial.Tilt.RequiresAi && (!_hasHorizon || _horizon is not null);

    private void UpdateControls()
    {
        _angle.Text = FormatTilt(_dial.Tilt, splitLine: true);
        _mark.Content = Text(_marking ? "CancelHorizon" : "MarkHorizon");
        _mark.IsEnabled = _variants.IsEnabled = !_busy;
        _showOriginal.IsEnabled = !_marking;
        _dial.IsEnabled = _reset.IsEnabled = !_busy && !_marking;
        _apply.IsEnabled = CanApplyManual;
        _generate.IsEnabled = _canGenerate && !_busy && !_marking && _dial.Tilt.Degrees >= .05;
        _apply.Opacity = _apply.IsEnabled ? 1 : .5;
        _generate.Opacity = _generate.IsEnabled ? 1 : .5;
        _acceptAi.Visibility = _returnToManual.Visibility = _candidate is null ? Visibility.Collapsed : Visibility.Visible;
        _acceptAi.IsEnabled = _returnToManual.IsEnabled = !_busy;
        _hint.Text = _marking
            ? string.Format(CultureInfo.CurrentCulture, Text(_invalidMarks ? "HorizonInvalid" : "HorizonHint"), _points.Count)
            : RequiresAcceptedAi ? Text(_candidate is null ? "AiRequired" : "AcceptAiToContinue")
            : _hasHorizon && _horizon is null ? Text("HorizonNeeded") : Text("TiltHint");
        TiltAcceptanceChanged?.Invoke();
    }

    private string FormatTilt(ThrowingGameTilt tilt, bool splitLine = false)
    {
        var parts = new List<string>(2);
        if (Math.Abs(tilt.Vertical) >= .05) parts.Add(Text(tilt.Vertical < 0 ? "Up" : "Down"));
        if (Math.Abs(tilt.Horizontal) >= .05) parts.Add(Text(tilt.Horizontal < 0 ? "Left" : "Right"));
        var angle = tilt.Degrees.ToString("0.#", CultureInfo.CurrentCulture) + "°";
        return parts.Count == 0 ? angle : angle + (splitLine ? "\n" : " · ") + string.Join(" / ", parts);
    }

    private void ApplyThemeResources()
    {
        _angle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _variantLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        var settings = new ResourceDictionary { Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative) };
        var toggles = new ResourceDictionary { Source = new Uri("/AIHub;component/Controls/MusicPoetryLibraryResources.xaml", UriKind.Relative) };
        _variants.Style = (Style)settings[typeof(ComboBox)];
        _variants.ItemContainerStyle = (Style)settings[typeof(ComboBoxItem)];
        _showOriginal.Style = (Style)toggles["MusicLibraryToggleStyle"];

        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding());
        text.SetValue(TextBlock.TextWrappingProperty, TextWrapping.Wrap);
        _variants.ItemTemplate = new DataTemplate { VisualTree = text };
    }

    private static Button CreateButton(string id, bool primary = false)
    {
        var button = new Button { MinHeight = 32, MinWidth = 0, Margin = new Thickness(0, 7, 5, 0), Padding = new Thickness(9, 4, 9, 4) };
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        SetId(button, id);
        return button;
    }

    private string Text(string key) => _localize("ThrowingGames.Perspective." + key);
    private static void SetId(DependencyObject element, string key) =>
        AutomationProperties.SetAutomationId(element, "ThrowingGames.Perspective." + key);
}
