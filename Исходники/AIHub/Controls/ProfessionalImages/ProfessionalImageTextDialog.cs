using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ScrollViewer = System.Windows.Controls.ScrollViewer;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub.Controls.ProfessionalImages;

internal sealed class ProfessionalImageTextDialog : Window
{
    private static readonly (string Key, string Font, string Prompt)[] Styles =
    [
        ("TextStyleGold", "Georgia", "ornate embossed antique gold foil, subtle bevel, warm metallic highlights"),
        ("TextStyleVintage", "Book Antiqua", "vintage letterpress print, sepia ink, softly weathered grain"),
        ("TextStyleNeon", "Segoe UI Semibold", "vivid cyan and magenta neon tubing, bright luminous strokes"),
        ("TextStyleHand", "Segoe Script", "hand-painted ink lettering, expressive brush, flowing watercolor texture"),
        ("TextStyleIce", "Georgia", "frosted ice lettering, pale blue crystalline texture, sharp cold highlights"),
        ("TextStyleChrome", "Impact", "brushed silver chrome letters, polished industrial surfaces, strong reflections")
    ];

    internal ProfessionalImageTextSpec? Value { get; private set; }
    internal string? ModelStyle { get; private set; }
    internal ProfessionalImageTextDraft? Draft { get; private set; }

    internal ProfessionalImageTextDialog(Window? owner, Func<string, string> text, bool ai, bool curved, double suggestedSize,
        ProfessionalImageTextDraft? draft = null)
    {
        if (owner is not null)
        {
            Owner = owner;
            Resources.MergedDictionaries.Add(owner.Resources);
        }
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        Title = text(ai ? curved ? "TextContour" : "TextDescribe" : "TextPlain");
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Width = Math.Min(600, SystemParameters.WorkArea.Width - 36);
        MaxHeight = SystemParameters.WorkArea.Height - 36;
        SizeToContent = SizeToContent.Height;
        SetResourceReference(BackgroundProperty, "PanelBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        SourceInitialized += ApplyTitleBar;
        var background = DependencyPropertyDescriptor.FromProperty(BackgroundProperty, typeof(Window));
        background.AddValueChanged(this, ApplyTitleBar);
        Closed += (_, _) => background.RemoveValueChanged(this, ApplyTitleBar);
        AutomationProperties.SetAutomationId(this, "ProfessionalImage.TextDialog");
        var content = new StackPanel { Margin = new(20) };
        Content = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var input = new TextBox { Text = draft?.Text ?? "", MinHeight = 32, MaxLength = ProfessionalImageTextRaster.MaxCharacters,
            VerticalContentAlignment = VerticalAlignment.Center };
        var style = new TextBox { MinHeight = 78, MaxLength = ProfessionalImageTextRaster.MaxStyle, AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = draft?.Description ?? "" };
        LiterarySpellChecking.Enable(input, text("PromptSpellingLanguage"));
        LiterarySpellChecking.Enable(style, text("PromptSpellingLanguage"));
        Label(input, ai ? "TextToDraw" : "TextValue", "TextValue");

        var families = Fonts.SystemFontFamilies.Select(family => family.Source).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        var automatic = text("TextFontAutomatic");
        var font = new ComboBox { ItemsSource = new[] { automatic }.Concat(families).ToArray(),
            SelectedItem = draft?.Font, MinHeight = 32, ToolTip = text("TextFontHint") };
        AutomationProperties.SetHelpText(font, text("TextFontHint"));
        font.SelectionChanged += (_, _) =>
        {
            if (font.SelectedIndex == 0) font.SelectedIndex = -1;
        };
        var size = new TextBox { Text = (draft?.Size ?? Math.Clamp(Math.Round(suggestedSize), 8, 512)).ToString(CultureInfo.CurrentCulture),
            MaxLength = 5, MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center };
        Label(font, "TextFont", "TextFont");
        Label(size, "TextSize", "TextSize");

        if (ai)
        {
            Label(style, "TextFontDescription", "TextStyle");
            var presets = new WrapPanel { Margin = new(0, 4, 0, 2) };
            foreach (var (key, _, _) in Styles)
            {
                var preset = CreateButton(key);
                preset.Click += (_, _) => style.Text = text(key + "Prompt");
                presets.Children.Add(preset);
            }
            content.Children.Add(presets);
        }
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 0), Visibility = Visibility.Collapsed };
        content.Children.Add(status);
        var buttons = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right, Margin = new(0, 10, 0, 0) };
        var accept = CreateButton(ai ? "TextGenerate" : "TextInsert");
        accept.IsDefault = true;
        accept.Click += (_, _) =>
        {
            var display = input.Text.Trim();
            var description = ai ? style.Text.Trim() : null;
            if (display.Length == 0 || display.Any(char.IsControl) ||
                !double.TryParse(size.Text, NumberStyles.Number, CultureInfo.CurrentCulture, out var pixels) ||
                !double.IsFinite(pixels) || pixels is < 8 or > 512 || ai && string.IsNullOrWhiteSpace(description))
            {
                status.Text = text(ai ? "TextFillStyle" : "TextFillPlain");
                status.Visibility = Visibility.Visible;
                return;
            }
            var preset = Styles.FirstOrDefault(item => description == text(item.Key + "Prompt"));
            var explicitFont = font.SelectedIndex > 0 ? font.SelectedItem as string : null;
            var defaultFont = ai ? "Georgia" : "Segoe UI";
            var family = explicitFont ?? families.FirstOrDefault(name => name.Equals(preset.Font ?? defaultFont, StringComparison.OrdinalIgnoreCase))
                ?? families.FirstOrDefault(name => name.Equals(defaultFont, StringComparison.OrdinalIgnoreCase)) ?? defaultFont;
            Draft = new(display, explicitFont, pixels, description);
            Value = new(display, family, pixels, description);
            ModelStyle = preset.Prompt ?? description;
            DialogResult = true;
        };
        var cancel = CreateButton("Cancel");
        cancel.IsCancel = true;
        buttons.Children.Add(accept);
        buttons.Children.Add(cancel);
        content.Children.Add(buttons);
        Loaded += (_, _) => input.Focus();

        void ApplyTitleBar(object? sender, EventArgs e)
        {
            if (Background is SolidColorBrush brush)
            {
                var color = brush.Color;
                WindowTitleBarThemeService.Apply(this, .2126 * color.R + .7152 * color.G + .0722 * color.B < 128);
            }
        }

        void Label(FrameworkElement field, string key, string id)
        {
            var label = new TextBlock { Text = text(key), Margin = new(0, 7, 0, 4) };
            AutomationProperties.SetLabeledBy(field, label);
            AutomationProperties.SetAutomationId(field, "ProfessionalImage." + id);
            content.Children.Add(label);
            content.Children.Add(field);
        }

        Button CreateButton(string key)
        {
            var button = new Button { Content = text(key), Padding = new(10, 4, 10, 4), MinWidth = 0,
                MinHeight = 31, Height = double.NaN, Margin = new(4) };
            button.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            AutomationProperties.SetAutomationId(button, "ProfessionalImage." + key);
            return button;
        }
    }
}
