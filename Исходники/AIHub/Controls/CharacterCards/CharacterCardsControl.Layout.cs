using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using Size = System.Windows.Size;
using Orientation = System.Windows.Controls.Orientation;
using MouseWheelEventArgs = System.Windows.Input.MouseWheelEventArgs;

namespace AIHub.Controls.CharacterCards;

internal sealed partial class CharacterCardsControl
{
    private readonly Button[] _add = new Button[3];
    private readonly Border[] _frames = new Border[3];
    private readonly BitmapSource[] _mannequins = new BitmapSource[3];

    private FrameworkElement BuildLayout()
    {
        InitializeComponent();
        _add[0] = _fileFront;
        _add[1] = _fileTurn;
        _add[2] = _fileBack;
        _frames[0] = _front;
        _frames[1] = _turn;
        _frames[2] = _back;
        RefreshLabels();
        var guides = new BitmapImage(new Uri("pack://application:,,,/AIHub;component/Assets/CharacterCardMannequins.png"));
        for (var i = 0; i < _add.Length; i++)
        {
            BitmapSource mannequin = i == 1
                ? new BitmapImage(new Uri("pack://application:,,,/AIHub;component/Assets/CharacterCardProfile.png"))
                : new CroppedBitmap(guides, new Int32Rect((i == 0 ? 295 : 1240) - 224, 0, 448, guides.PixelHeight));
            mannequin.Freeze();
            _mannequins[i] = mannequin;
            ShowView(i, null);
        }
        SizeChanged += (_, e) => FitCanvas(e.NewSize);
        _looksScroll.SizeChanged += (_, _) => ResizeLooks();
        return _canvas;
    }

    private void RefreshLabels()
    {
        string[] labels = [
            "Title", "Library", "CreateTab", "Wardrobe", "Folder", "Browse", "Name", "NameHint", "Age", "Gender", "Female", "Male",
            "Beige", "BeigeTip", "ThreeViews", "Create", "Regenerate", "Pick", "Send", "Input", "Attach",
            "RemoveSample", "Discuss", "Draw", "Basis", "Cancel", "Resume", "Pause", "Add",
            "User", "Advisor", "Sent", "Selected", "RemoveLook", "CopyMessage", "BasisSelected", "BasisSample", "BasisDiscussion"
        ];
        foreach (var key in labels) Resources["Cards." + key] = T(key);
        string[] directions = ["Front", "Turn", "Back"];
        for (var i = 0; i < _add.Length; i++)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new TextBlock { Text = "\uE8E5", Style = (Style)FindResource("Icon") });
            row.Children.Add(new TextBlock { Text = T("Add") });
            _add[i].Content = row;
            AutomationProperties.SetName(_frames[i], T(directions[i]));
            AutomationProperties.SetName(_add[i], $"{T("Add")} · {T(directions[i])}");
        }
    }

    private void FitCanvas(Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        // The shell already provides its own margins and the Back button.
        var scale = Math.Min(size.Width / 1550, size.Height / 740);
        if (scale > 1) scale = Math.Max(1, Math.Min(size.Width / 1884, size.Height / 880));
        scale = Math.Min(size.Width / 1180, Math.Max(.73, scale));
        _canvas.LayoutTransform = new ScaleTransform(scale, scale);
        _nameField.Width = Math.Clamp(size.Width / scale - 1100, 164, 306);
        var side = Math.Clamp((size.Width / scale - 1824) / 2, 0, 30);
        _canvas.Margin = new Thickness(side, 0, side, 4);
        _input.MaxHeight = size.Height / scale < 690 ? 68 : 123;
    }

    private static ImageBrush PictureBrush(BitmapSource image) =>
        new(image) { Stretch = Stretch.Uniform, AlignmentX = AlignmentX.Center, AlignmentY = AlignmentY.Center };

    private static Color UpperEdge(BitmapSource image, int inset = 0)
    {
        var pixel = new byte[4];
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        converted.CopyPixels(new Int32Rect(inset, inset, 1, 1), pixel, 4, 0);
        return pixel[3] < 255 ? Color.FromRgb(128, 128, 128) : Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    private void ShowView(int index, BitmapSource? image)
    {
        var source = image ?? _mannequins[index];
        // Extend the neutral edge behind a portrait. Never crop hair or feet to fill a wide box.
        var frame = _frames[index];
        // The outermost pixel of a generated guide can be a different shade from its backdrop.
        frame.Background = new SolidColorBrush(UpperEdge(source, image is null ? 16 : 0));
        frame.Child = new Border
        {
            CornerRadius = frame.CornerRadius,
            Background = PictureBrush(source),
            Margin = image is null ? new Thickness(0, 3, 0, 3) : default
        };
    }

    private void ShowCard(BitmapSource? image)
    {
        if (image is null)
        {
            _card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            _card.Child = null;
            _avatar.Fill = null;
            _avatar.Visibility = Visibility.Collapsed;
            return;
        }
        _avatar.Visibility = Visibility.Visible;
        _card.Background = new SolidColorBrush(UpperEdge(image));
        _card.Child = new Border { CornerRadius = _card.CornerRadius, Background = PictureBrush(image) };
        _avatar.Fill = new ImageBrush(image)
        {
            ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
            Viewbox = new Rect(.115, 0, .103, .183),
            Stretch = Stretch.UniformToFill
        };
    }

    private void ShowSample(string? filename, BitmapSource? image)
    {
        _sampleFrame.Visibility = image is null ? Visibility.Collapsed : Visibility.Visible;
        _samplePhoto.Background = image is null ? null : PictureBrush(image);
        _sampleTitle.Text = filename ?? "";
        _sampleTitle.ToolTip = filename;
    }

    private Button CopyMessageButton(string text)
    {
        var copy = new Button
        {
            Content = new TextBlock { Text = "\uE8C8", Style = (Style)FindResource("Icon"), FontSize = 15, Margin = default },
            Width = 28, Height = 26, Padding = default, BorderThickness = default,
            Background = System.Windows.Media.Brushes.Transparent
        };
        copy.SetResourceReference(ToolTipProperty, "Cards.CopyMessage");
        copy.SetResourceReference(AutomationProperties.NameProperty, "Cards.CopyMessage");
        AutomationProperties.SetAutomationId(copy, "Cards.Copy." + _chat.Children.Count);
        copy.Click += (_, _) => Guard(() =>
        {
            try
            {
                CopyText(text);
                if (!_busy && _warmAttempt is null) Status("Copied");
            }
            catch (System.Runtime.InteropServices.ExternalException) { Status("ClipboardBusy"); }
        });
        return copy;
    }

    private void AddMessage(string kind, string text, string? note = null)
    {
        var heading = kind switch { "advisor" => "Advisor", "sent" => "Sent", "selected" => "Selected", _ => "User" };
        var body = new StackPanel();
        var label = new TextBlock { FontSize = 16, FontWeight = FontWeights.SemiBold };
        label.SetResourceReference(TextBlock.TextProperty, "Cards." + heading);
        label.SetResourceReference(TextBlock.ForegroundProperty, kind == "advisor" ? "KaraokeChangeBrush" : "ChatUserTextBrush");
        var header = new DockPanel();
        var copy = CopyMessageButton(text);
        DockPanel.SetDock(copy, Dock.Right);
        header.Children.Add(copy);
        if (kind == "sent")
        {
            var icon = new TextBlock { Text = "\uE724", Style = (Style)FindResource("Icon") };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "ChatUserTextBrush");
            header.Children.Add(icon);
        }
        header.Children.Add(label);
        body.Children.Add(header);

        System.Windows.Controls.TextBox Selectable(string value, double size)
        {
            var field = new System.Windows.Controls.TextBox
            {
                IsReadOnly = true, IsUndoEnabled = false, IsReadOnlyCaretVisible = true,
                Text = value, FontSize = size, TextWrapping = TextWrapping.Wrap, AcceptsReturn = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Padding = default, Margin = new Thickness(0, 5, 0, 0)
            };
            body.Children.Add(field);
            return field;
        }
        var message = Selectable(text, 18);
        AutomationProperties.SetAutomationId(message, "Cards.Message." + _chat.Children.Count);
        if (!string.IsNullOrWhiteSpace(note))
            Selectable(note, 15).SetResourceReference(ForegroundProperty, "KaraokeChangeBrush");
        var card = new Border
        {
            Child = body, CornerRadius = new CornerRadius(8), Padding = new Thickness(8, 8, 8, 8), Margin = new Thickness(0, 0, 0, 4)
        };
        if (kind == "sent")
        {
            card.SetResourceReference(Border.BackgroundProperty, "StepBadgeBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
            card.BorderThickness = new Thickness(1);
        }
        _chat.Children.Add(card);
    }

    private double LookWidth => Math.Clamp((_looksScroll.ActualWidth - 8) / 5, 123, 202);

    private void ResizeLooks()
    {
        foreach (StackPanel item in _looks.Children)
        {
            item.Width = LookWidth;
            ((Grid)item.Children[0]).Height = (LookWidth - 16) * 9 / 16 + 6;
        }
    }

    private void AddLook(string title, BitmapSource image, bool selected, Action choose, Action? remove)
    {
        var width = LookWidth;
        var item = new StackPanel { Width = width };
        var preview = new Grid { Height = (width - 16) * 9 / 16 + 6, Margin = new Thickness(5, 2, 5, 3) };
        var pick = new Button
        {
            Background = PictureBrush(image), Height = double.NaN, VerticalAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(selected ? 3 : 1),
            Padding = default, ToolTip = title
        };
        RenderOptions.SetBitmapScalingMode(pick, BitmapScalingMode.HighQuality);
        pick.SetResourceReference(BorderBrushProperty, selected ? "AccentBrush" : "LineBrush");
        AutomationProperties.SetAutomationId(pick, "Cards.Look." + _looks.Children.Count);
        AutomationProperties.SetName(pick, title);
        pick.Click += (_, _) => choose();
        preview.Children.Add(pick);
        if (remove is not null)
        {
            var close = new Button
            {
                Content = "×", FontSize = 19, Width = 27, Height = 27, MinHeight = 0, MinWidth = 0,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(5), Padding = default, Visibility = Visibility.Hidden
            };
            close.SetResourceReference(ToolTipProperty, "Cards.RemoveLook");
            close.SetResourceReference(AutomationProperties.NameProperty, "Cards.RemoveLook");
            AutomationProperties.SetAutomationId(close, "Cards.RemoveLook." + _looks.Children.Count);
            close.Click += (_, _) => remove();
            void Reveal() => close.Visibility = item.IsMouseOver || item.IsKeyboardFocusWithin
                ? Visibility.Visible : Visibility.Hidden;
            item.MouseEnter += (_, _) => Reveal();
            item.MouseLeave += (_, _) => Reveal();
            item.IsKeyboardFocusWithinChanged += (_, _) => Reveal();
            preview.Children.Add(close);
        }
        item.Children.Add(preview);
        var caption = new TextBlock
        {
            FontSize = 15, FontWeight = selected ? FontWeights.SemiBold : FontWeights.Regular,
            Text = title, TextTrimming = TextTrimming.CharacterEllipsis, TextAlignment = TextAlignment.Center, Margin = new Thickness(3, 0, 3, 0)
        };
        if (selected) caption.SetResourceReference(TextBlock.ForegroundProperty, "ChatUserTextBrush");
        item.Children.Add(caption);
        _looks.Children.Add(item);
        if (selected) item.Loaded += (_, _) => item.BringIntoView();
    }

    private void ScrollLooks(object sender, MouseWheelEventArgs e)
    {
        if (_looksScroll.ScrollableWidth <= 0) return;
        _looksScroll.ScrollToHorizontalOffset(_looksScroll.HorizontalOffset - Math.Sign(e.Delta) * LookWidth);
        e.Handled = true;
    }
}
