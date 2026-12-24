using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using SystemColors = System.Windows.SystemColors;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls;

internal sealed class ImageGenerationSizeWindow : Window
{
    internal (int Width, int Height) Value { get; private set; }

    internal ImageGenerationSizeWindow(FrameworkElement source, Func<string, string> localize,
        string modelId, int width, int height)
    {
        string L(string key) => localize("Generation." + key);
        Value = (width, height);
        Title = L("CustomSize");
        AutomationProperties.SetAutomationId(this, "Generation.CustomSize");
        if (GetWindow(source) is { IsLoaded: true } owner) Owner = owner;
        WindowStartupLocation = Owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Width = 460;
        MaxWidth = SystemParameters.WorkArea.Width;
        MaxHeight = SystemParameters.WorkArea.Height;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        ApplyTheme(source);

        var ideogram = IdeogramSession.Supports(modelId);
        var maximum = ImageGenerationCatalog.Get(modelId).MaximumSide;
        var root = new DockPanel { Margin = new Thickness(18) };
        Content = root;
        var buttons = new Grid { Margin = new Thickness(0, 16, 0, 0) };
        buttons.ColumnDefinitions.Add(new());
        buttons.ColumnDefinitions.Add(new());
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(buttons);
        var apply = new Button
        {
            Content = new TextBlock { Text = L("ApplySize"), Foreground = Brushes.White },
            IsDefault = true, TabIndex = 2, Margin = new Thickness(0, 0, 5, 0),
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center
        };
        apply.SetResourceReference(StyleProperty, "SettingsPrimaryActionStyle");
        AutomationProperties.SetAutomationId(apply, "Generation.ApplySize");
        AutomationProperties.SetName(apply, L("ApplySize"));
        buttons.Children.Add(apply);
        var cancel = new Button
        {
            Content = localize("Common.Cancel"), IsCancel = true, TabIndex = 3, Margin = new Thickness(5, 0, 0, 0),
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Center
        };
        cancel.Click += (_, _) => DialogResult = false;
        AutomationProperties.SetAutomationId(cancel, "Generation.CancelSize");
        Grid.SetColumn(cancel, 1);
        buttons.Children.Add(cancel);

        var body = new StackPanel();
        root.Children.Add(new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Focusable = false });
        var fields = new Grid();
        fields.ColumnDefinitions.Add(new());
        fields.ColumnDefinitions.Add(new());
        body.Children.Add(fields);
        var w = Field(0, "Width", width);
        var h = Field(1, "Height", height);
        var hint = new TextBlock
        {
            Text = ideogram ? L("Ideogram.Limits") : string.Format(L("SizeHint"), maximum),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0)
        };
        AutomationProperties.SetAutomationId(hint, "Generation.SizeHint");
        body.Children.Add(hint);
        var error = new TextBlock { Visibility = Visibility.Collapsed, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetAutomationId(error, "Generation.InvalidSize");
        body.Children.Add(error);
        Loaded += (_, _) => { w.Focus(); w.SelectAll(); };
        w.TextChanged += ClearError;
        h.TextChanged += ClearError;
        apply.Click += (_, _) =>
        {
            if (!ReadSide(w, out var x)) { Invalid(w); return; }
            if (!ReadSide(h, out var y) || (ideogram && !IdeogramSizes.Valid(x, y))) { Invalid(h); return; }
            Value = (x, y);
            DialogResult = true;
        };

        TextBox Field(int column, string key, int initial)
        {
            var group = new StackPanel { Margin = column == 0 ? new Thickness(0, 0, 5, 0) : new Thickness(5, 0, 0, 0) };
            Grid.SetColumn(group, column);
            fields.Children.Add(group);
            var label = new TextBlock { Text = L(key), Margin = new Thickness(0, 0, 0, 6) };
            group.Children.Add(label);
            var box = new TextBox { Text = initial.ToString(), TabIndex = column, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetAutomationId(box, "Generation." + key);
            AutomationProperties.SetLabeledBy(box, label);
            group.Children.Add(box);
            return box;
        }

        bool ReadSide(TextBox box, out int side) => int.TryParse(box.Text, out side)
            && side >= 256 && side <= maximum && side % (ideogram ? 16 : 64) == 0;
        void ClearError(object sender, TextChangedEventArgs e) => error.Visibility = Visibility.Collapsed;
        void Invalid(TextBox field)
        {
            error.Text = ideogram ? L("Ideogram.Invalid") : L("InvalidSize") + " · 256–" + maximum;
            error.Visibility = Visibility.Visible;
            field.Focus();
            field.SelectAll();
            error.BringIntoView();
        }
    }

    private void ApplyTheme(FrameworkElement source)
    {
        // A separate Window cannot resolve the host's brushes through its Owner.
        Resources.MergedDictionaries.Add(new ResourceDictionary
            { Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative) });
        Resources["PanelBrush"] = source.TryFindResource("PanelBrush") ?? SystemColors.WindowBrush;
        Resources["TextPrimaryBrush"] = source.TryFindResource("TextPrimaryBrush") ?? SystemColors.WindowTextBrush;
        Resources["TextSecondaryBrush"] = source.TryFindResource("TextSecondaryBrush") ?? Resources["TextPrimaryBrush"];
        Resources["LineBrush"] = source.TryFindResource("LineBrush") ?? SystemColors.ActiveBorderBrush;
        Resources["SecondaryButtonBackgroundBrush"] = source.TryFindResource("SecondaryButtonBackgroundBrush") ?? Resources["PanelBrush"];
        Resources["AccentBrush"] = source.TryFindResource("AccentBrush") ?? SystemColors.HighlightBrush;
        Resources["UiBodyFontSize"] = source.TryFindResource("UiBodyFontSize") ?? 16d;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        SourceInitialized += (_, _) =>
        {
            if (Background is SolidColorBrush brush)
            {
                var c = brush.Color;
                WindowTitleBarThemeService.Apply(this, .2126 * c.R + .7152 * c.G + .0722 * c.B < 128);
            }
        };
    }
}
