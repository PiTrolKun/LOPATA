using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameStartEditor : UserControl
{
    private const string Prefix = ThrowingGameStartMenu.Prefix;
    private readonly ThrowingGameProjects _store;
    private readonly string _projectId;
    private readonly ThrowingGameStartMenu _preview;
    private readonly CheckBox _lockProportions;
    private readonly Button _clearLogo;
    private readonly TextBlock _status = SmallText();
    private readonly List<Action<Func<string, string>>> _localizeElements = [];
    private ThrowingGameStartSettings _settings;
    private ImageSource? _logo;
    private Func<string, string> _localize;
    private string? _statusKey;

    internal ThrowingGameStartEditor(Func<string, string> localize, ThrowingGameProjects store, ThrowingGameProject project)
    {
        _store = store;
        _projectId = project.Id;
        _localize = localize;
        AutomationProperties.SetAutomationId(this, Prefix + "Editor");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        var visuals = ThrowingGameStartMenu.ReadVisuals(store, project);
        _settings = visuals.Settings;
        _logo = visuals.Logo;
        _preview = new ThrowingGameStartMenu(localize, visuals.Background, editing: true);
        _preview.Update(_settings, _logo);
        _preview.FrameChanged += frame => Commit(settings => settings with { Frame = frame });

        var previewPanel = new DockPanel { Margin = new Thickness(0, 0, 16, 0) };
        var previewTitle = Label("PreviewTitle", true);
        previewTitle.Margin = new Thickness(0, 0, 0, 10);
        DockPanel.SetDock(previewTitle, Dock.Top);
        previewPanel.Children.Add(previewTitle);
        previewPanel.Children.Add(_preview);

        var options = new StackPanel();
        options.Children.Add(Label("Title", true));
        options.Children.Add(Label("FrameHint"));
        _lockProportions = new CheckBox { IsChecked = _settings.LockProportions, Margin = new Thickness(0, 10, 0, 4) };
        _lockProportions.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        _lockProportions.SetResourceReference(FontSizeProperty, "UiSmallFontSize");
        AutomationProperties.SetAutomationId(_lockProportions, Prefix + "LockProportions");
        _localizeElements.Add(t => _lockProportions.Content = t(Prefix + "LockProportions"));
        _lockProportions.Click += (_, _) => Commit(settings => settings with { LockProportions = _lockProportions.IsChecked == true });
        options.Children.Add(_lockProportions);
        options.Children.Add(ActionButton("ResetFrame", () => Commit(settings => settings with { Frame = null })));
        options.Children.Add(Heading("AuthorLogo"));
        var logoActions = new WrapPanel();
        logoActions.Children.Add(ActionButton("ChooseLogo", ChooseLogo));
        _clearLogo = ActionButton("ClearLogo", () => Commit(settings => settings with { Logo = null }));
        _clearLogo.IsEnabled = _settings.Logo is not null;
        logoActions.Children.Add(_clearLogo);
        options.Children.Add(logoActions);
        options.Children.Add(Heading("AuthorLinks"));

        for (var slot = 0; slot < ThrowingGameStartSettings.LinkCount; slot++)
            options.Children.Add(CreateLinkEditor(slot));
        AutomationProperties.SetAutomationId(_status, Prefix + "EditorStatus");
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        options.Children.Add(_status);
        var scroll = new ScrollViewer
        {
            Content = options, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var layout = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(), new ColumnDefinition { Width = new GridLength(260) } },
            Children = { previewPanel, scroll }
        };
        Grid.SetColumn(scroll, 1);
        var outer = new Border { Child = layout, Padding = new Thickness(16), CornerRadius = new CornerRadius(8) };
        outer.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        Content = outer;
        if (visuals.Failed) _statusKey = "ReadFailed";
        Configure(localize);
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        foreach (var update in _localizeElements) update(localize);
        _preview.Configure(localize);
        _status.Text = _statusKey is null ? string.Empty : localize(Prefix + _statusKey);
    }

    private FrameworkElement CreateLinkEditor(int slot)
    {
        var (labelRow, label) = CreateLinkField("LinkLabel", "LinkLabelSlot", "EditLinkLabel", slot,
            _settings.LinkLabels?[slot], ThrowingGameStartSettings.MaxLinkLabelLength);
        var (addressRow, address) = CreateLinkField("LinkAddress", "LinkSlot", "EditLink", slot,
            _settings.Links[slot], 2048);
        var apply = new Button
        {
            Content = "✓", Width = 36, Height = 34, Padding = new Thickness(0),
            Margin = new Thickness(6, 0, 0, 0), FontSize = 17
        };
        apply.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(apply, Prefix + "ApplyLink." + (slot + 1));
        _localizeElements.Add(t =>
        {
            var caption = string.Format(t(Prefix + "ApplyLink"), slot + 1);
            apply.ToolTip = caption;
            AutomationProperties.SetName(apply, caption);
        });
        apply.Click += (_, _) => CommitLink(label, address, slot);
        var fields = new StackPanel { Children = { labelRow, addressRow } };
        fields.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            CommitLink(label, address, slot);
            e.Handled = true;
        };
        var pair = new DockPanel { Margin = new Thickness(0, 0, 0, 10), Children = { apply, fields } };
        DockPanel.SetDock(apply, Dock.Right);
        return pair;
    }

    private (FrameworkElement Row, TextBox Input) CreateLinkField(string labelKey, string nameKey, string id, int slot,
        string? value, int maxLength)
    {
        var input = new TextBox
        {
            Text = value ?? string.Empty, MaxLength = maxLength, MinHeight = 28,
            VerticalContentAlignment = VerticalAlignment.Center
        };
        input.SetResourceReference(TextBox.BackgroundProperty, "WindowBackgroundBrush");
        input.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        input.SetResourceReference(TextBox.BorderBrushProperty, "LineBrush");
        input.SetResourceReference(FontSizeProperty, "UiSmallFontSize");
        AutomationProperties.SetAutomationId(input, Prefix + id + "." + (slot + 1));
        _localizeElements.Add(t => AutomationProperties.SetName(input, string.Format(t(Prefix + nameKey), slot + 1)));
        var label = Label(labelKey);
        label.Width = 77;
        label.VerticalAlignment = VerticalAlignment.Center;
        label.Margin = new Thickness(0, 0, 5, 0);
        var row = new DockPanel { Margin = new Thickness(0, 0, 0, 3), Children = { label, input } };
        return (row, input);
    }

    private void CommitLink(TextBox labelField, TextBox addressField, int slot)
    {
        var label = Read(labelField);
        var url = Read(addressField);
        if (!ThrowingGameStartSettings.ValidLinkLabel(label))
        {
            ShowStatus("InvalidLinkLabel");
            return;
        }
        if (url is not null && !ThrowingGameStartSettings.TryGetLink(url, out _))
        {
            ShowStatus("InvalidLink");
            return;
        }
        if (url == _settings.Links[slot] && label == _settings.LinkLabels?[slot]) return;
        Commit(settings =>
        {
            var links = (string?[])settings.Links.Clone();
            var labels = settings.LinkLabels is { } saved
                ? (string?[])saved.Clone() : new string?[ThrowingGameStartSettings.LinkCount];
            links[slot] = url;
            labels[slot] = label;
            return settings with { Links = links, LinkLabels = labels.All(string.IsNullOrEmpty) ? null : labels };
        });

        static string? Read(TextBox field) => field.Text.Trim() is { Length: > 0 } value ? value : null;
    }

    private void ChooseLogo()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = _localize(Prefix + "ChooseLogo"),
            Filter = _localize(Prefix + "ImageFilter"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var image = ThrowingGameStartMenu.LoadImage(dialog.FileName, 400);
            Commit(settings => settings, dialog.FileName, image);
        }
        catch (Exception error) when (ThrowingGameStartMenu.IsReadError(error))
        {
            Trace.TraceWarning("Throwing game logo: {0}", error.GetType().Name);
            ShowStatus("InvalidLogo");
        }
    }

    private void Commit(Func<ThrowingGameStartSettings, ThrowingGameStartSettings> change,
        string? logoSource = null, ImageSource? logo = null)
    {
        try
        {
            _settings = _store.ChangeStartScreen(_projectId, change, logoSource);
            if (logoSource is not null) _logo = logo;
            else if (_settings.Logo is null) _logo = null;
            ShowStatus("Saved");
        }
        catch (Exception error) when (ThrowingGameStartMenu.IsReadError(error))
        {
            Trace.TraceWarning("Throwing game start screen save: {0}", error.GetType().Name);
            ShowStatus("SaveFailed");
        }
        _preview.Update(_settings, _logo);
        _lockProportions.IsChecked = _settings.LockProportions;
        _clearLogo.IsEnabled = _settings.Logo is not null;
    }

    private TextBlock Heading(string key)
    {
        var label = Label(key, true);
        label.Margin = new Thickness(0, 14, 0, 6);
        return label;
    }

    private TextBlock Label(string key, bool bold = false)
    {
        var text = SmallText();
        if (bold)
        {
            text.FontWeight = FontWeights.SemiBold;
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            text.SetResourceReference(TextBlock.FontSizeProperty, "UiBodyFontSize");
        }
        _localizeElements.Add(t => text.Text = t(Prefix + key));
        return text;
    }

    private static TextBlock SmallText()
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        text.SetResourceReference(TextBlock.FontSizeProperty, "UiSmallFontSize");
        return text;
    }

    private Button ActionButton(string key, Action click)
    {
        var button = new Button { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 5, 0) };
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        AutomationProperties.SetAutomationId(button, Prefix + key);
        button.Click += (_, _) => click();
        _localizeElements.Add(t => button.Content = t(Prefix + key));
        return button;
    }

    private void ShowStatus(string key)
    {
        _statusKey = key;
        _status.Text = _localize(Prefix + key);
    }
}
