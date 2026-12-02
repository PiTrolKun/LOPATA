using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Cursor = System.Windows.Input.Cursor;
using Cursors = System.Windows.Input.Cursors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Point = System.Windows.Point;
using Rectangle = System.Windows.Shapes.Rectangle;
using SystemColors = System.Windows.SystemColors;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameLayoutControl : UserControl
{
    private const string KeyPrefix = "ThrowingGames.Layout.";
    private const double ArrowSize = 32;
    private const double HandleSize = 18;
    private const double MinimumViewSize = 0.025;
    private const int MaxExpansionPercent = 500;
    private static readonly Brush FrameBrush = MakeBrush(255, 72, 215, 132);
    private static readonly Brush ArrowBrush = MakeBrush(255, 229, 82, 92);
    private static readonly Brush FlightBrush = MakeBrush(225, 145, 228, 174);

    private readonly Canvas _canvas = new() { ClipToBounds = true, MinHeight = 320, Background = Brushes.Transparent };
    private readonly Image _image = new() { Stretch = Stretch.Fill, IsHitTestVisible = false };
    private readonly TextBlock _areaTitle = CreateText();
    private readonly TextBlock _imageError = CreateText();
    private readonly TextBlock _sampleHint = CreateText("TextSecondaryBrush");
    private readonly TextBlock _shovelTitle = CreateText();
    private readonly TextBlock _sizeTitle = CreateText();
    private readonly TextBlock _enemyTitle = CreateText();
    private readonly TextBlock _enemyHint = CreateText("TextSecondaryBrush");
    private readonly TextBlock _travelHint = CreateText("TextSecondaryBrush");
    private readonly TextBlock _sizeValue = CreateText();
    private readonly Slider _size = new() { SmallChange = 0.002, LargeChange = 0.015 };
    private readonly Rectangle[] _flightMarkers = new Rectangle[5];
    private readonly Dictionary<ThrowingGameExpansionDirection, Button> _arrows = [];
    private readonly Thumb _camera;
    private readonly Thumb _resizeLeft;
    private readonly Thumb _resizeRight;
    private readonly Thumb _shovel;
    private readonly Thumb _enemy;
    private readonly Thumb _shovelSample;
    private readonly Thumb _enemySample;
    private readonly bool _canExpand;
    private readonly Action<ThrowingGameExpansionDirection, int, string?> _expandRequested;
    private Func<string, string> _localize;
    private Rect _imageBounds = Rect.Empty;
    private int _pixelWidth;
    private int _pixelHeight;
    private bool _updatingSize;

    internal ThrowingGameLayout Layout { get; private set; }
    internal string ImagePath { get; private set; }
    internal event Action? Changed;

    internal ThrowingGameLayoutControl(Func<string, string> localize, string imagePath, ThrowingGameLayout layout,
        bool expand, Action<ThrowingGameExpansionDirection, int, string?> expandRequested)
    {
        _localize = localize;
        _canExpand = expand;
        _expandRequested = expandRequested;
        ImagePath = imagePath;
        Layout = layout;
        AutomationProperties.SetAutomationId(this, "ThrowingGames.Layout");
        SetId(_canvas, "Canvas");
        SetId(_size, "ShovelSize");
        SetId(_imageError, "ImageError");

        _canvas.Children.Add(_image);
        InitializeExpansionPreview();
        for (var index = 0; index < _flightMarkers.Length; index++)
        {
            var marker = new Rectangle
            {
                Stroke = FlightBrush, StrokeThickness = 1,
                StrokeDashArray = new DoubleCollection { 4, 4 },
                IsHitTestVisible = false
            };
            _flightMarkers[index] = marker;
            _canvas.Children.Add(marker);
        }

        _camera = CreateThumb("CameraFrame", new Border
        {
            BorderThickness = new Thickness(2),
            BorderBrush = FrameBrush,
            Background = Brushes.Transparent
        }, Cursors.SizeAll);
        _resizeLeft = CreateResizeThumb("CameraResizeLeft", "↙", Cursors.SizeNESW);
        _resizeRight = CreateResizeThumb("CameraResizeRight", "↘", Cursors.SizeNWSE);
        AttachDrag(_camera, MoveCamera);
        AttachDrag(_resizeLeft, (x, y) => ResizeCamera(x, y, resizeFromLeft: true));
        AttachDrag(_resizeRight, (x, y) => ResizeCamera(x, y, resizeFromLeft: false));
        _canvas.Children.Add(_camera);

        _shovel = CreateThumb("Shovel", CreateSample(false), Cursors.SizeAll);
        _enemy = CreateThumb("Enemy", CreateSample(true), Cursors.SizeAll);
        _canvas.Children.Add(_enemy);
        _canvas.Children.Add(_shovel);
        AttachDrag(_shovel, (x, y) => MoveSample(x, y, enemy: false));
        AttachDrag(_enemy, (x, y) => MoveSample(x, y, enemy: true));
        _canvas.Children.Add(_resizeLeft);
        _canvas.Children.Add(_resizeRight);

        if (expand)
        {
            CreateArrow(ThrowingGameExpansionDirection.Left, "←");
            CreateArrow(ThrowingGameExpansionDirection.Right, "→");
            CreateArrow(ThrowingGameExpansionDirection.Up, "↑");
            CreateArrow(ThrowingGameExpansionDirection.Down, "↓");
        }

        _shovelSample = CreatePaletteSample(false);
        _enemySample = CreatePaletteSample(true);
        Content = BuildWorkspace();
        Configure(localize);
        _canvas.SizeChanged += (_, _) => RenderScene();
        UpdateSizeSlider();
        AttachSizeHistory();
        _size.ValueChanged += (_, e) =>
        {
            if (_updatingSize || !IsEnabled || _image.Source is null) return;
            var previous = Layout;
            UpdateLayout(Layout with { ShovelSize = e.NewValue });
            if (_sizeDragStart is null) FinishLayoutChange(previous);
        };

        try
        {
            SetImage(LoadImage(imagePath));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FileFormatException
            or NotSupportedException or ArgumentException or COMException)
        {
            _imageError.Visibility = Visibility.Visible;
            _size.IsEnabled = false;
            RenderScene();
        }
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _areaTitle.Text = Text("WorkingArea");
        _imageError.Text = Text("ImageError");
        _sampleHint.Text = Text("DragSamples");
        _shovelTitle.Text = Text("Shovel");
        _enemyTitle.Text = Text("Enemy");
        _sizeTitle.Text = Text("ShovelSize");
        _enemyHint.Text = Text("EnemyScale");
        _travelHint.Text = Text("TravelArea");
        NameControl(_canvas, "WorkingArea");
        NameControl(_camera, "CameraFrame");
        NameControl(_resizeLeft, "CameraResize");
        NameControl(_resizeRight, "CameraResize");
        NameControl(_shovel, "Shovel");
        NameControl(_enemy, "Enemy");
        NameControl(_shovelSample, "Shovel");
        NameControl(_enemySample, "Enemy");
        NameControl(_size, "ShovelSize");
        ConfigureExpansionPreview();
        ConfigureHistory();
        foreach (var (direction, arrow) in _arrows)
            NameControl(arrow, $"Expand{direction}");
        UpdateSizeText();
    }

    internal void SetBusy(bool busy) => IsEnabled = !busy;

    internal void ApplyExpansion(string imagePath, ThrowingGameExpansionDirection direction)
    {
        var image = LoadImage(imagePath);
        var previous = new EditState(ImagePath, Layout);
        if (_pixelWidth > 0 && _pixelHeight > 0)
        {
            // The unchanged axis identifies the original content scale even if the model resized the whole result.
            var horizontal = direction is ThrowingGameExpansionDirection.Left or ThrowingGameExpansionDirection.Right;
            var widthScale = horizontal ? Math.Min(1, (_pixelWidth * (double)image.Height) / (_pixelHeight * (double)image.Width)) : 1;
            var heightScale = horizontal ? 1 : Math.Min(1, (_pixelHeight * (double)image.Width) / (_pixelWidth * (double)image.Height));
            var left = direction == ThrowingGameExpansionDirection.Left ? 1 - widthScale : 0;
            var top = direction == ThrowingGameExpansionDirection.Up ? 1 - heightScale : 0;
            Layout = Layout with
            {
                ViewX = left + Layout.ViewX * widthScale,
                ViewY = top + Layout.ViewY * heightScale,
                ViewWidth = Layout.ViewWidth * widthScale,
                ViewHeight = Layout.ViewHeight * heightScale,
                ShovelX = left + Layout.ShovelX * widthScale,
                ShovelY = top + Layout.ShovelY * heightScale,
                ShovelSize = Layout.ShovelSize * heightScale,
                EnemyX = left + Layout.EnemyX * widthScale,
                EnemyY = top + Layout.EnemyY * heightScale
            };
        }

        ImagePath = imagePath;
        SetImage(image);
        UpdateSizeSlider();
        RecordEdit(previous);
    }

    private FrameworkElement BuildWorkspace()
    {
        var area = new Grid();
        area.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        area.RowDefinitions.Add(new RowDefinition());
        area.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _areaTitle.Margin = new Thickness(0, 0, 0, 6);
        _areaTitle.FontWeight = FontWeights.SemiBold;
        _areaTitle.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        area.Children.Add(BuildHistoryHeader());

        var stage = new Grid { ClipToBounds = true };
        stage.Children.Add(_canvas);
        _imageError.HorizontalAlignment = HorizontalAlignment.Center;
        _imageError.VerticalAlignment = VerticalAlignment.Center;
        _imageError.Visibility = Visibility.Collapsed;
        stage.Children.Add(_imageError);
        Grid.SetRow(stage, 1);
        area.Children.Add(stage);

        if (_canExpand)
        {
            _travelHint.HorizontalAlignment = HorizontalAlignment.Center;
            _travelHint.TextAlignment = TextAlignment.Center;
            _travelHint.Margin = new Thickness(0, 8, 0, 0);
            Grid.SetRow(_travelHint, 2);
            area.Children.Add(_travelHint);
        }

        var palette = BuildPalette();
        var workspace = new Grid { MaxWidth = 1500, MaxHeight = 700 };
        workspace.ColumnDefinitions.Add(new ColumnDefinition());
        var paletteColumn = new ColumnDefinition { Width = new GridLength(222) };
        workspace.ColumnDefinitions.Add(paletteColumn);
        workspace.RowDefinitions.Add(new RowDefinition());
        workspace.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        workspace.Children.Add(area);
        workspace.Children.Add(palette);
        Grid.SetColumn(palette, 1);
        workspace.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 650;
            paletteColumn.Width = new GridLength(narrow ? 0 : 222);
            Grid.SetColumn(palette, narrow ? 0 : 1);
            Grid.SetRow(palette, narrow ? 1 : 0);
            palette.Margin = narrow ? new Thickness(0, 12, 0, 0) : new Thickness(14, 0, 0, 0);
        };
        return workspace;
    }

    private Border BuildPalette()
    {
        var options = new StackPanel();
        _sampleHint.Margin = new Thickness(0, 0, 0, 10);
        options.Children.Add(_sampleHint);
        options.Children.Add(CreateSampleRow(_shovelSample, _shovelTitle));
        var sizeHeader = new DockPanel { Margin = new Thickness(0, 9, 0, 2) };
        DockPanel.SetDock(_sizeValue, Dock.Right);
        _sizeValue.Margin = new Thickness(8, 0, 0, 0);
        sizeHeader.Children.Add(_sizeValue);
        sizeHeader.Children.Add(_sizeTitle);
        options.Children.Add(sizeHeader);
        options.Children.Add(_size);
        var labels = new StackPanel();
        labels.Children.Add(_enemyTitle);
        labels.Children.Add(_enemyHint);
        var enemyRow = CreateSampleRow(_enemySample, labels);
        enemyRow.Margin = new Thickness(0, 16, 0, 0);
        options.Children.Add(enemyRow);

        var palette = new Border
        {
            Padding = new Thickness(12),
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(14, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = options
        };
        palette.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        palette.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return palette;
    }

    private static DockPanel CreateSampleRow(Thumb sample, FrameworkElement label)
    {
        var row = new DockPanel();
        DockPanel.SetDock(sample, Dock.Left);
        sample.Margin = new Thickness(0, 0, 9, 0);
        row.Children.Add(sample);
        label.VerticalAlignment = VerticalAlignment.Center;
        row.Children.Add(label);
        return row;
    }

    private static (BitmapSource Bitmap, int Width, int Height) LoadImage(string path)
    {
        using var stream = File.OpenRead(path);
        var (width, height) = ReadImageDimensions(stream);
        stream.Position = 0;
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = stream;
        if (width >= height)
            bitmap.DecodePixelWidth = Math.Min(width, 2000);
        else
            bitmap.DecodePixelHeight = Math.Min(height, 2000);
        bitmap.EndInit();
        bitmap.Freeze();
        return (bitmap, width, height);
    }

    private void SetImage((BitmapSource Bitmap, int Width, int Height) image)
    {
        _image.Source = image.Bitmap;
        _pixelWidth = image.Width;
        _pixelHeight = image.Height;
        _imageError.Visibility = Visibility.Collapsed;
        _size.IsEnabled = true;
        RenderScene();
    }

    private void RenderScene()
    {
        var reserve = _canExpand ? ArrowSize + 6 : 0;
        var width = _canvas.ActualWidth - reserve * 2;
        var height = _canvas.ActualHeight - reserve * 2;
        var ready = _image.Source is not null && width > 0 && height > 0;
        _image.Visibility = _shovel.Visibility = _enemy.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        _camera.Visibility = _resizeLeft.Visibility = _resizeRight.Visibility =
            ready && _canExpand ? Visibility.Visible : Visibility.Collapsed;
        foreach (var arrow in _arrows.Values)
            arrow.Visibility = ready ? Visibility.Visible : Visibility.Collapsed;
        foreach (var marker in _flightMarkers)
            marker.Visibility = Visibility.Collapsed;
        if (!ready)
        {
            _imageBounds = Rect.Empty;
            PlaceExpansionPreview(Rect.Empty, 0);
            return;
        }

        var expandedWidth = _expansionPreview?.Width ?? _pixelWidth;
        var expandedHeight = _expansionPreview?.Height ?? _pixelHeight;
        var scale = Math.Min(width / expandedWidth, height / expandedHeight);
        var world = new Rect((_canvas.ActualWidth - expandedWidth * scale) / 2,
            (_canvas.ActualHeight - expandedHeight * scale) / 2, expandedWidth * scale, expandedHeight * scale);
        _imageBounds = new Rect(world.X + (_expansionPreview?.WorldX ?? 0) * scale,
            world.Y + (_expansionPreview?.WorldY ?? 0) * scale, _pixelWidth * scale, _pixelHeight * scale);
        Place(_image, _imageBounds.X, _imageBounds.Y, _imageBounds.Width, _imageBounds.Height);
        PlaceExpansionPreview(world, scale);
        PlaceSample(_shovel, Layout.ShovelX, Layout.ShovelY, Layout.ShovelSize);
        PlaceSample(_enemy, Layout.EnemyX, Layout.EnemyY, Layout.ShovelSize * ThrowingGameTopObjectSizes.OpponentRatio);
        if (_canExpand)
        {
            var camera = new Rect(_imageBounds.X + _imageBounds.Width * Layout.ViewX, _imageBounds.Y + _imageBounds.Height * Layout.ViewY,
                _imageBounds.Width * Layout.ViewWidth, _imageBounds.Height * Layout.ViewHeight);
            Place(_camera, camera.X, camera.Y, camera.Width, camera.Height);
            var handleTop = Math.Clamp(camera.Bottom - HandleSize, _imageBounds.Top, _imageBounds.Bottom);
            _resizeLeft.Visibility = camera.Width >= 2 * HandleSize ? Visibility.Visible : Visibility.Collapsed;
            Place(_resizeLeft, camera.Left, handleTop, HandleSize, HandleSize);
            Place(_resizeRight, Math.Max(_imageBounds.Left, camera.Right - HandleSize), handleTop, HandleSize, HandleSize);
            PlaceArrows(world);
            PlaceFlightMarkers(camera, world);
        }
    }

    private void PlaceSample(Thumb sample, double x, double y, double size)
    {
        var sprite = (FrameworkElement)sample.Tag;
        var height = _imageBounds.Height * size;
        sprite.Width = height * 0.62;
        sprite.Height = height;
        var hitWidth = Math.Max(24, sprite.Width);
        var hitHeight = Math.Max(24, sprite.Height);
        Place(sample, _imageBounds.X + _imageBounds.Width * x - hitWidth / 2,
            _imageBounds.Y + _imageBounds.Height * y - hitHeight / 2, hitWidth, hitHeight);
    }

    private void PlaceArrows(Rect bounds)
    {
        var centerX = bounds.X + (bounds.Width - ArrowSize) / 2;
        var centerY = bounds.Y + (bounds.Height - ArrowSize) / 2;
        Place(_arrows[ThrowingGameExpansionDirection.Left], bounds.Left - ArrowSize - 4, centerY, ArrowSize, ArrowSize);
        Place(_arrows[ThrowingGameExpansionDirection.Right], bounds.Right + 4, centerY, ArrowSize, ArrowSize);
        Place(_arrows[ThrowingGameExpansionDirection.Up], centerX, bounds.Top - ArrowSize - 4, ArrowSize, ArrowSize);
        Place(_arrows[ThrowingGameExpansionDirection.Down], centerX, bounds.Bottom + 4, ArrowSize, ArrowSize);
    }

    private void PlaceFlightMarkers(Rect camera, Rect bounds)
    {
        var right = (bounds.Right - camera.Right) / camera.Width;
        var left = (camera.Left - bounds.Left) / camera.Width;
        var down = (bounds.Bottom - camera.Bottom) / camera.Height;
        var up = (camera.Top - bounds.Top) / camera.Height;
        var horizontal = Math.Max(left, right) >= Math.Max(down, up);
        var forward = horizontal ? right >= left : down >= up;
        var available = horizontal ? Math.Max(left, right) : Math.Max(down, up);
        for (var index = 0; index < _flightMarkers.Length && index + 1 <= available + 1e-9; index++)
        {
            var offset = forward ? index + 1 : -(index + 1);
            var x = horizontal ? camera.X + offset * camera.Width : camera.X;
            var y = horizontal ? camera.Y : camera.Y + offset * camera.Height;
            var marker = _flightMarkers[index];
            Place(marker, x, y, camera.Width, camera.Height);
            marker.Visibility = Visibility.Visible;
        }
    }

    private void MoveCamera(double x, double y)
    {
        UpdateLayout(Layout with
        {
            ViewX = Math.Clamp(Layout.ViewX + x, 0, Math.Max(0, 1 - Layout.ViewWidth)),
            ViewY = Math.Clamp(Layout.ViewY + y, 0, Math.Max(0, 1 - Layout.ViewHeight))
        });
    }

    private void ResizeCamera(double x, double y, bool resizeFromLeft)
    {
        var left = Layout.ViewX;
        var right = left + Layout.ViewWidth;
        var minWidth = Math.Min(Layout.ViewWidth, MinimumViewSize);
        var maxHeight = Math.Max(0, 1 - Layout.ViewY);
        var minHeight = Math.Min(maxHeight, Math.Min(Layout.ViewHeight, MinimumViewSize));
        if (resizeFromLeft)
            left = Math.Clamp(left + x, 0, Math.Max(0, right - minWidth));
        else
            right = Math.Clamp(right + x, Math.Min(1, left + minWidth), 1);

        UpdateLayout(Layout with
        {
            ViewX = left,
            ViewWidth = right - left,
            ViewHeight = Math.Clamp(Layout.ViewHeight + y, minHeight, maxHeight)
        });
    }

    private void MoveSample(double x, double y, bool enemy)
    {
        var centerX = (enemy ? Layout.EnemyX : Layout.ShovelX) + x;
        var centerY = (enemy ? Layout.EnemyY : Layout.ShovelY) + y;
        SetSamplePosition(Math.Clamp(centerX, 0, 1), Math.Clamp(centerY, 0, 1), enemy);
    }

    private void SetSamplePosition(double x, double y, bool enemy) => UpdateLayout(enemy
        ? Layout with { EnemyX = x, EnemyY = y }
        : Layout with { ShovelX = x, ShovelY = y });

    private void AttachDrag(Thumb thumb, Action<double, double> apply)
    {
        ThrowingGameLayout? original = null;
        Point lastPointer = default;
        thumb.DragStarted += (_, _) =>
        {
            original = Layout;
            lastPointer = Mouse.GetPosition(_canvas);
        };
        thumb.DragDelta += (_, _) =>
        {
            if (!IsEnabled || _imageBounds.IsEmpty)
                return;
            var pointer = Mouse.GetPosition(_canvas);
            apply((pointer.X - lastPointer.X) / _imageBounds.Width, (pointer.Y - lastPointer.Y) / _imageBounds.Height);
            lastPointer = pointer;
        };
        thumb.DragCompleted += (_, e) =>
        {
            FinishLayoutChange(original, e.Canceled);
            original = null;
        };
        thumb.PreviewKeyDown += (_, e) =>
        {
            if (!IsEnabled || _imageBounds.IsEmpty)
                return;
            var delta = e.Key switch
            {
                Key.Left => new Point(-0.01, 0), Key.Right => new Point(0.01, 0),
                Key.Up => new Point(0, -0.01), Key.Down => new Point(0, 0.01),
                _ => default
            };
            if (delta == default)
                return;
            var previous = Layout;
            apply(delta.X, delta.Y);
            FinishLayoutChange(previous);
            e.Handled = true;
        };
    }

    private Thumb CreatePaletteSample(bool enemy)
    {
        var thumb = CreateThumb(enemy ? "EnemySample" : "ShovelSample", CreateSample(enemy), Cursors.Hand);
        thumb.Focusable = false;
        thumb.Width = 38;
        thumb.Height = 46;
        ThrowingGameLayout? original = null;
        thumb.DragStarted += (_, _) => original = Layout;
        thumb.DragDelta += (_, _) =>
        {
            var point = Mouse.GetPosition(_canvas);
            if (IsEnabled && _imageBounds.Contains(point))
                SetSamplePosition((point.X - _imageBounds.X) / _imageBounds.Width, (point.Y - _imageBounds.Y) / _imageBounds.Height, enemy);
        };
        thumb.DragCompleted += (_, e) =>
        {
            FinishLayoutChange(original, e.Canceled);
            original = null;
        };
        return thumb;
    }

    private void UpdateLayout(ThrowingGameLayout layout)
    {
        if (Layout == layout)
            return;
        Layout = layout;
        UpdateSizeText();
        RenderScene();
    }

    private void UpdateSizeSlider()
    {
        _updatingSize = true;
        _size.Minimum = Math.Min(0.005, Layout.ShovelSize);
        _size.Maximum = Math.Max(0.25, Layout.ShovelSize);
        _size.Value = Layout.ShovelSize;
        _updatingSize = false;
        UpdateSizeText();
    }

    private void UpdateSizeText() => _sizeValue.Text = Layout.ShovelSize.ToString("P1", CultureInfo.CurrentCulture);

    private void CreateArrow(ThrowingGameExpansionDirection direction, string glyph)
    {
        var button = new Button
        {
            Content = glyph,
            FontSize = 24,
            Padding = new Thickness(0),
            Foreground = ArrowBrush,
            Cursor = Cursors.Hand
        };
        button.SetResourceReference(BackgroundProperty, "PanelBrush");
        button.SetResourceReference(BorderBrushProperty, "LineBrush");
        SetId(button, $"Expand{direction}");
        button.Click += (_, _) => AskExpansion(direction);
        _arrows.Add(direction, button);
        _canvas.Children.Add(button);
    }

    private void AskExpansion(ThrowingGameExpansionDirection direction)
    {
        if (!IsEnabled || _image.Source is null || _expansionPreview is not null)
            return;

        var owner = Window.GetWindow(this);
        var dialog = new Window
        {
            Title = Text("ExpansionTitle"),
            Owner = owner,
            WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            ResizeMode = ResizeMode.NoResize,
            MinWidth = 360,
            Background = TryFindResource("WindowBackgroundBrush") as Brush ?? SystemColors.WindowBrush,
            Foreground = TryFindResource("TextPrimaryBrush") as Brush ?? SystemColors.WindowTextBrush,
            FontFamily = FontFamily,
            FontSize = FontSize
        };
        SetId(dialog, "ExpansionDialog");

        var prompt = new TextBlock { Text = Text("ExpansionPercent"), TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        var input = new TextBox { Text = "100", MinWidth = 92, Padding = new Thickness(5, 3, 5, 3) };
        SetId(input, "ExpansionPercent");
        AutomationProperties.SetLabeledBy(input, prompt);
        var amount = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        amount.Children.Add(input);
        amount.Children.Add(new TextBlock { Text = "%", Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        var error = new TextBlock
        {
            Text = Text("ExpansionValueError"), TextWrapping = TextWrapping.Wrap, MaxWidth = 360,
            Margin = new Thickness(0, 8, 0, 0), Foreground = ArrowBrush, Visibility = Visibility.Collapsed
        };
        var wishesLabel = new TextBlock { Text = Text("ExpansionWishes"), Margin = new Thickness(0, 12, 0, 4), TextWrapping = TextWrapping.Wrap };
        var wishes = new TextBox
        {
            MinWidth = 300, Height = 90, Padding = new Thickness(5, 3, 5, 3),
            AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            MaxLength = ThrowingGameExpansion.MaxWishesLength
        };
        SetId(wishes, "ExpansionWishes");
        AutomationProperties.SetLabeledBy(wishes, wishesLabel);
        var accept = new Button { Content = Text("Expand"), IsDefault = true, MinWidth = 95, Padding = new Thickness(12, 5, 12, 5) };
        var cancel = new Button
        {
            Content = Text("Cancel"), IsCancel = true, MinWidth = 95,
            Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 5, 12, 5)
        };
        SetId(accept, "Expand");
        SetId(cancel, "Cancel");
        var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        actions.Children.Add(accept);
        actions.Children.Add(cancel);
        var body = new StackPanel { Width = 340, Margin = new Thickness(18) };
        body.Children.Add(prompt);
        body.Children.Add(amount);
        body.Children.Add(error);
        body.Children.Add(wishesLabel);
        body.Children.Add(wishes);
        body.Children.Add(actions);
        dialog.Content = body;
        dialog.Loaded += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        var percent = 100;
        accept.Click += (_, _) =>
        {
            if (int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out percent)
                && percent is >= 1 and <= MaxExpansionPercent)
            {
                dialog.DialogResult = true;
                return;
            }
            error.Visibility = Visibility.Visible;
            input.Focus();
            input.SelectAll();
        };

        if (dialog.ShowDialog() == true)
            _expandRequested(direction, percent, wishes.Text);
    }

    private static Thumb CreateResizeThumb(string id, string glyph, Cursor cursor)
    {
        var label = new TextBlock
        {
            Text = glyph, FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.Black,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var border = new Border { Background = FrameBrush, CornerRadius = new CornerRadius(3), Child = label };
        return CreateThumb(id, border, cursor);
    }

    private static Thumb CreateThumb(string id, FrameworkElement content, Cursor cursor)
    {
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.ContentProperty, new TemplateBindingExtension(TagProperty));
        frame.AppendChild(presenter);
        var thumb = new Thumb
        {
            Tag = content, Cursor = cursor, Focusable = true,
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = frame }
        };
        SetId(thumb, id);
        return thumb;
    }

    private static FrameworkElement CreateSample(bool enemy)
    {
        var drawing = new DrawingGroup();
        using (var context = drawing.Open())
        {
            context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, 38, 60));
            if (enemy)
            {
                var silhouette = MakeBrush(188, 110, 177, 251);
                var outline = new System.Windows.Media.Pen(MakeBrush(230, 217, 233, 255), 1.2);
                context.DrawGeometry(silhouette, outline, Geometry.Parse("M 8,51 L 7,31 Q 7,19 19,19 Q 31,19 31,31 L 30,51 L 25,56 L 19,51 L 13,56 Z"));
                context.DrawEllipse(silhouette, outline, new Point(19, 14), 8, 9);
                context.DrawEllipse(Brushes.White, null, new Point(16, 13), 1.3, 1.5);
                context.DrawEllipse(Brushes.White, null, new Point(22, 13), 1.3, 1.5);
            }
            else
            {
                var outline = new System.Windows.Media.Pen(MakeBrush(255, 46, 55, 71), 1.4);
                context.DrawGeometry(MakeBrush(255, 222, 178, 107), outline, Geometry.Parse("M 23,12 L 26,14 L 15,40 L 11,38 Z M 22,6 L 31,9 L 29,14 L 20,10 Z"));
                context.DrawGeometry(MakeBrush(255, 179, 209, 229), outline, Geometry.Parse("M 8,34 L 21,39 L 18,51 Q 15,58 7,56 Q 3,53 4,47 Z"));
            }
        }
        var source = new DrawingImage(drawing);
        source.Freeze();
        return new Image { Source = source, Stretch = Stretch.Uniform, IsHitTestVisible = false };
    }

    private static Brush MakeBrush(byte alpha, byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromArgb(alpha, red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static TextBlock CreateText(string brush = "TextPrimaryBrush")
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        block.SetResourceReference(TextBlock.FontSizeProperty, "UiBodyFontSize");
        return block;
    }

    private static void Place(FrameworkElement element, double x, double y, double width, double height)
    {
        Canvas.SetLeft(element, x);
        Canvas.SetTop(element, y);
        element.Width = width;
        element.Height = height;
    }

    private string Text(string key) => _localize(KeyPrefix + key);

    private static void SetId(DependencyObject element, string key) => AutomationProperties.SetAutomationId(element, KeyPrefix + key);

    private void NameControl(DependencyObject element, string key)
    {
        var name = Text(key);
        AutomationProperties.SetName(element, name);
        ToolTipService.SetToolTip(element, name);
    }
}
