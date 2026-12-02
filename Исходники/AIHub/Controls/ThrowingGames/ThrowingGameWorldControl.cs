using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Control = System.Windows.Controls.Control;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;
using RadioButton = System.Windows.Controls.RadioButton;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameWorldControl : UserControl
{
    private const string KeyPrefix = "ThrowingGames.World.";
    private const int PreviewSize = 640;

    private readonly TextBlock _perspectiveTitle = CreateHeading();
    private readonly TextBlock _imageTitle = CreateHeading();
    private readonly TextBlock _sideLabel = CreateText();
    private readonly TextBlock _topLabel = CreateText();
    private readonly TextBlock _emptyPreview = CreateText("TextSecondaryBrush");
    private readonly TextBlock _imageError = CreateText();
    private readonly TextBlock _fileName = CreateText("TextSecondaryBrush");
    private readonly Image _preview = new() { Stretch = Stretch.Uniform, MaxHeight = 152 };
    private readonly RadioButton _side;
    private readonly RadioButton _top;
    private readonly Button _chooseImage;
    private readonly CheckBox _expand;
    private readonly CheckBox _correct;
    private readonly CheckBox _refine;
    private readonly Button _next;
    private readonly Func<Window?, string?> _pickImage;
    private Func<string, string> _localize;
    private bool _busy;

    internal ThrowingGameWorldSettings Settings { get; private set; }
    internal string? PendingImagePath { get; private set; }
    internal event Action? Changed;

    internal ThrowingGameWorldControl(Func<string, string> localize, ThrowingGameWorldSettings settings,
        string? savedImagePath, Action next, Func<Window?, string?>? pickImage = null, string? savedImageName = null)
    {
        _localize = localize;
        _pickImage = pickImage ?? PickImage;
        Settings = settings;
        AutomationProperties.SetAutomationId(this, "ThrowingGames.World");

        var body = new StackPanel { MaxWidth = 1080, HorizontalAlignment = HorizontalAlignment.Stretch };
        body.Children.Add(_perspectiveTitle);
        var perspectives = new UniformGrid { Columns = 2 };
        var perspectiveStyle = CreatePerspectiveCardStyle();
        var groupName = $"ThrowingGamePerspective.{Guid.NewGuid():N}";
        _side = CreatePerspectiveCard(ThrowingGamePerspective.Side, _sideLabel, "PerspectiveSide", groupName, perspectiveStyle);
        _top = CreatePerspectiveCard(ThrowingGamePerspective.Top, _topLabel, "PerspectiveTop", groupName, perspectiveStyle);
        _side.Margin = new Thickness(0, 0, 6, 0);
        _top.Margin = new Thickness(6, 0, 0, 0);
        perspectives.Children.Add(_side);
        perspectives.Children.Add(_top);
        body.Children.Add(perspectives);

        _chooseImage = CreateButton("ChooseImage", "SecondaryButtonStyle");
        _chooseImage.HorizontalAlignment = HorizontalAlignment.Left;
        _chooseImage.Click += (_, _) => ChooseImage();
        var imageActions = new StackPanel();
        imageActions.Children.Add(_imageTitle);
        imageActions.Children.Add(_chooseImage);
        _fileName.Margin = new Thickness(0, 8, 0, 0);
        _fileName.TextTrimming = TextTrimming.CharacterEllipsis;
        _fileName.TextWrapping = TextWrapping.NoWrap;
        SetAutomationId(_fileName, "ImageName");
        imageActions.Children.Add(_fileName);

        var previewContents = new Grid();
        SetAutomationId(_preview, "ImagePreview");
        _emptyPreview.TextAlignment = TextAlignment.Center;
        _emptyPreview.VerticalAlignment = VerticalAlignment.Center;
        previewContents.Children.Add(_emptyPreview);
        previewContents.Children.Add(_preview);
        var previewFrame = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            MinHeight = 112,
            Padding = new Thickness(8),
            Child = previewContents
        };
        previewFrame.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        previewFrame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");

        var images = new Grid { Margin = new Thickness(0, 22, 0, 0) };
        var imagePreviewColumn = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) };
        var imageGapColumn = new ColumnDefinition { Width = new GridLength(16) };
        images.ColumnDefinitions.Add(new ColumnDefinition());
        images.ColumnDefinitions.Add(imageGapColumn);
        images.ColumnDefinitions.Add(imagePreviewColumn);
        images.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        images.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        images.Children.Add(imageActions);
        images.Children.Add(previewFrame);
        Grid.SetColumn(previewFrame, 2);
        images.SizeChanged += (_, e) =>
        {
            var narrow = e.NewSize.Width < 420;
            imageGapColumn.Width = new GridLength(narrow ? 0 : 16);
            imagePreviewColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(previewFrame, narrow ? 0 : 2);
            Grid.SetRow(previewFrame, narrow ? 1 : 0);
            previewFrame.Margin = narrow ? new Thickness(0, 10, 0, 0) : new Thickness();
        };
        body.Children.Add(images);
        SetAutomationId(_imageError, "ImageError");
        _imageError.Margin = new Thickness(0, 8, 0, 0);
        _imageError.Visibility = Visibility.Collapsed;
        body.Children.Add(_imageError);

        var options = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        _expand = CreateOption("ExpandWorld", settings.ExpandWorld, value => Settings with { ExpandWorld = value });
        _correct = CreateOption("CorrectPerspective", settings.CorrectPerspective, value => Settings with { CorrectPerspective = value });
        _refine = CreateOption("RefineWithAi", settings.RefineWithAi, value => Settings with { RefineWithAi = value });
        options.Children.Add(_expand);
        options.Children.Add(_correct);
        options.Children.Add(_refine);
        body.Children.Add(options);

        _next = CreateButton("Next", "PrimaryButtonStyle");
        _next.Margin = new Thickness(0, 18, 0, 0);
        _next.HorizontalAlignment = HorizontalAlignment.Center;
        _next.Click += (_, _) =>
        {
            if (CanGoNext)
                next();
        };
        body.Children.Add(_next);
        Content = body;

        Configure(localize);
        if (savedImagePath is not null)
            ShowImage(savedImagePath, savedImageName);
        UpdateNext();
    }

    internal bool IsReady => Settings.Perspective.HasValue && _preview.Source is not null;

    private bool CanGoNext => !_busy && IsReady;

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        _perspectiveTitle.Text = Text("PerspectiveTitle");
        _imageTitle.Text = Text("ImageTitle");
        _sideLabel.Text = Text("Side");
        _topLabel.Text = Text("Top");
        AutomationProperties.SetName(_side, _sideLabel.Text);
        AutomationProperties.SetName(_top, _topLabel.Text);
        _chooseImage.Content = Text("ChooseImage");
        _emptyPreview.Text = Text("NoImage");
        AutomationProperties.SetName(_preview, Text("ImagePreview"));
        _imageError.Text = Text("ImageError");
        _expand.Content = Text("ExpandWorld");
        _correct.Content = Text("CorrectPerspective");
        _refine.Content = Text("RefineWithAi");
        _next.Content = Text("Next");
    }

    internal void SetBusy(bool busy)
    {
        _busy = busy;
        IsEnabled = !busy;
        UpdateNext();
    }

    internal void MarkSaved() => PendingImagePath = null;

    private string Text(string key) => _localize(KeyPrefix + key);

    private void ChooseImage()
    {
        if (_busy)
            return;

        var selected = _pickImage(Window.GetWindow(this));
        if (string.IsNullOrWhiteSpace(selected) || !ShowImage(selected))
            return;

        PendingImagePath = Path.GetFullPath(selected);
        UpdateNext();
        Changed?.Invoke();
    }

    private string? PickImage(Window? owner)
    {
        var dialog = new OpenFileDialog
        {
            Title = Text("ChooseImage"),
            Filter = Text("ImageFilter"),
            CheckFileExists = true,
            Multiselect = false,
            RestoreDirectory = true
        };
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true ? dialog.FileName : null;
    }

    private bool ShowImage(string path, string? originalName = null)
    {
        try
        {
            if (!Path.IsPathFullyQualified(path))
                throw new ArgumentException("The image path must be absolute.", nameof(path));

            using var stream = File.OpenRead(path);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder or BmpBitmapDecoder or GifBitmapDecoder or TiffBitmapDecoder)
                || decoder.Frames.Count == 0)
                throw new FileFormatException();

            var frame = decoder.Frames[0];
            var width = frame.PixelWidth;
            var height = frame.PixelHeight;
            stream.Position = 0;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.StreamSource = stream;
            if (width >= height)
                bitmap.DecodePixelWidth = Math.Min(width, PreviewSize);
            else
                bitmap.DecodePixelHeight = Math.Min(height, PreviewSize);
            bitmap.EndInit();
            bitmap.Freeze();

            _preview.Source = bitmap;
            _fileName.Text = originalName ?? Path.GetFileName(path);
            _fileName.ToolTip = _fileName.Text;
            _emptyPreview.Visibility = Visibility.Collapsed;
            _imageError.Visibility = Visibility.Collapsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException
            or FileFormatException or ArgumentException or COMException)
        {
            _imageError.Visibility = Visibility.Visible;
            return false;
        }
    }

    private void UpdateNext()
    {
        _next.IsEnabled = CanGoNext;
        _next.Opacity = CanGoNext ? 1 : 0.5;
    }

    private RadioButton CreatePerspectiveCard(ThrowingGamePerspective perspective, TextBlock label, string id,
        string groupName, Style style)
    {
        var content = new StackPanel();
        content.Children.Add(ThrowingGamePerspectiveIllustration.Create(perspective));
        label.TextAlignment = TextAlignment.Center;
        label.FontWeight = FontWeights.SemiBold;
        label.Margin = new Thickness(0, 8, 0, 0);
        content.Children.Add(label);

        var card = new RadioButton
        {
            Content = content,
            GroupName = groupName,
            Style = style,
            IsChecked = Settings.Perspective == perspective
        };
        SetAutomationId(card, id);
        card.Checked += (_, _) =>
        {
            Settings = Settings with { Perspective = perspective };
            UpdateNext();
            Changed?.Invoke();
        };
        return card;
    }

    private static Style CreatePerspectiveCardStyle()
    {
        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        frame.SetValue(Border.PaddingProperty, new Thickness(12, 10, 12, 10));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(2));
        frame.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        frame.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        frame.AppendChild(presenter);

        var style = new Style(typeof(RadioButton));
        style.Setters.Add(new Setter(Control.TemplateProperty, new ControlTemplate(typeof(RadioButton)) { VisualTree = frame }));
        style.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("PanelBrush")));
        style.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("LineBrush")));
        style.Setters.Add(new Setter(CursorProperty, System.Windows.Input.Cursors.Hand));

        var hover = new Trigger { Property = IsMouseOverProperty, Value = true };
        hover.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("AccentBrush")));
        style.Triggers.Add(hover);
        var selected = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        selected.Setters.Add(new Setter(Control.BackgroundProperty, new DynamicResourceExtension("StepBadgeBrush")));
        selected.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("AccentBrush")));
        style.Triggers.Add(selected);
        var focused = new Trigger { Property = IsKeyboardFocusedProperty, Value = true };
        focused.Setters.Add(new Setter(Control.BorderBrushProperty, new DynamicResourceExtension("TextPrimaryBrush")));
        style.Triggers.Add(focused);
        return style;
    }

    private CheckBox CreateOption(string id, bool isChecked, Func<bool, ThrowingGameWorldSettings> update)
    {
        var option = new CheckBox
        {
            Margin = new Thickness(0, 4, 22, 4),
            VerticalContentAlignment = VerticalAlignment.Center,
            IsChecked = isChecked
        };
        SetAutomationId(option, id);
        option.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        option.SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        option.Checked += (_, _) => Update(true);
        option.Unchecked += (_, _) => Update(false);
        return option;

        void Update(bool value)
        {
            Settings = update(value);
            Changed?.Invoke();
        }
    }

    private static Button CreateButton(string id, string style)
    {
        var button = new Button();
        button.SetResourceReference(StyleProperty, style);
        SetAutomationId(button, id);
        return button;
    }

    private static TextBlock CreateText(string brush = "TextPrimaryBrush")
    {
        var block = new TextBlock { TextWrapping = TextWrapping.Wrap };
        block.SetResourceReference(TextBlock.ForegroundProperty, brush);
        block.SetResourceReference(TextBlock.FontSizeProperty, "UiBodyFontSize");
        return block;
    }

    private static TextBlock CreateHeading()
    {
        var block = CreateText();
        block.FontWeight = FontWeights.SemiBold;
        block.Margin = new Thickness(0, 0, 0, 8);
        block.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
        return block;
    }

    private static void SetAutomationId(DependencyObject control, string id) =>
        AutomationProperties.SetAutomationId(control, KeyPrefix + id);
}
