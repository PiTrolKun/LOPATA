using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Services.Diagnostics;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;

namespace AIHub;

// This window only selects a versioned test. Its inputs, execution and report belong to StandService.
internal sealed partial class StandWindow : Window
{
    private readonly Func<string, string> _text;
    private readonly Func<(string Root, int Connections)> _settings;
    private readonly Action? _openComponents;
    private readonly TextBox _search = new() { MinHeight = 34, Padding = new(8, 5, 8, 5), FontSize = 15, MaxLength = 100 };
    private readonly StackPanel _choices = new(), _history = new(), _details = new();
    private readonly TextBlock _message, _historyNotice, _work;
    private readonly System.Windows.Controls.ProgressBar _progress = new() { Height = 6, Minimum = 0, Maximum = 1 };
    private readonly Button _run, _stop, _save;
    private readonly Border _library, _review;
    private readonly ScrollViewer _scroll = new()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
    };
    private StandCase? _selected;
    private StandResult? _result;
    private bool _changingQuery;

    internal StandWindow(Window owner, Func<string, string> text, Func<(string Root, int Connections)> settings,
        Action? openComponents = null)
    {
        Owner = owner;
        if (owner.TryFindResource("WindowBackgroundBrush") != null)
            Resources = owner.Resources;
        else
        {
            // Standalone hosts can have a plain WPF owner without the shell dictionaries.
            MainWindow.ApplyShellColors(Resources, dark: false);
            Resources.MergedDictionaries.Add(owner.Resources);
        }
        FontFamily = owner.FontFamily;
        UseLayoutRounding = true;
        SourceInitialized += (_, _) => ApplyTitleTheme();
        Icon = owner.Icon;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        _text = text;
        _settings = settings;
        _openComponents = openComponents;
        Title = T("Title");
        AutomationProperties.SetAutomationId(this, "Stand.Window");
        Width = Math.Min(1090, SystemParameters.WorkArea.Width);
        Height = Math.Min(790, SystemParameters.WorkArea.Height);
        MinWidth = Math.Min(510, Width);
        MinHeight = Math.Min(400, Height);
        SetResourceReference(BackgroundProperty, "WindowBackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        var root = new DockPanel { Margin = new(20, 16, 20, 12) };
        Content = root;
        var header = new StackPanel();
        header.Children.Add(Label(T("Heading"), 24, true));
        header.Children.Add(Label(T("Intro"), 15, muted: true));
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        _message = Label("", 14);
        _work = Label("", 15, true);
        AutomationProperties.SetAutomationId(_message, "Stand.Message");
        AutomationProperties.SetLiveSetting(_message, AutomationLiveSetting.Polite);
        AutomationProperties.SetAutomationId(_work, "Stand.Stage");
        AutomationProperties.SetAutomationId(_progress, "Stand.Progress");
        var footer = new StackPanel { Margin = new(0, 8, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        footer.Children.Add(_progress);
        footer.Children.Add(_work);
        footer.Children.Add(_message);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right };
        _run = Command("Run", T("Run"), true);
        _run.Click += async (_, _) => await RunSelectedAsync();
        _stop = Command("Stop", T("Stop"));
        _stop.Click += (_, _) => RequestStop();
        _save = Command("Save", T("Save"));
        _save.Click += async (_, _) => await SaveSelectedAsync();
        actions.Children.Add(_run);
        actions.Children.Add(_stop);
        actions.Children.Add(_save);
        var close = Command("Close", _text("About.Close"));
        close.Click += (_, _) => Close();
        actions.Children.Add(close);
        footer.Children.Add(actions);
        var navigation = new StackPanel();
        navigation.Children.Add(Label(T("Search"), 15, true));
        AutomationProperties.SetName(_search, T("Search"));
        AutomationProperties.SetAutomationId(_search, "Stand.Search");
        _search.SetResourceReference(BackgroundProperty, "SecondaryButtonBackgroundBrush");
        _search.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        _search.SetResourceReference(BorderBrushProperty, "LineBrush");
        _search.SetResourceReference(TextBox.CaretBrushProperty, "TextPrimaryBrush");
        _progress.SetResourceReference(BackgroundProperty, "LineBrush");
        _progress.SetResourceReference(ForegroundProperty, "AccentBrush");
        _progress.SetResourceReference(BorderBrushProperty, "LineBrush");
        _search.TextChanged += (_, _) => { if (!_changingQuery) Filter(); };
        navigation.Children.Add(_search);
        navigation.Children.Add(Label(T("SearchHint"), 13, muted: true));
        navigation.Children.Add(_choices);
        navigation.Children.Add(Label(T("History"), 16, true, top: 16));
        _historyNotice = Label(T("Loading"), 13, muted: true);
        navigation.Children.Add(_historyNotice);
        navigation.Children.Add(new ScrollViewer
        {
            Content = _history, MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        });
        _library = Card(navigation);
        _review = Card(_details);
        _review.VerticalAlignment = VerticalAlignment.Top;
        var panels = new Grid();
        panels.ColumnDefinitions.Add(new() { Width = new(310) });
        panels.ColumnDefinitions.Add(new());
        panels.RowDefinitions.Add(new() { Height = GridLength.Auto });
        panels.RowDefinitions.Add(new() { Height = GridLength.Auto });
        panels.Children.Add(_library);
        panels.Children.Add(_review);
        root.Children.Add(_scroll);
        _scroll.Content = panels;
        void ArrangePanels(double width)
        {
            var narrow = width < 805;
            panels.ColumnDefinitions[0].Width = narrow ? new(1, GridUnitType.Star) : new(310);
            panels.ColumnDefinitions[1].Width = narrow ? new(0) : new(1, GridUnitType.Star);
            Grid.SetColumn(_review, narrow ? 0 : 1);
            Grid.SetRow(_review, narrow ? 1 : 0);
            _library.Margin = narrow ? new(0, 0, 0, 12) : new(0, 0, 14, 0);
        }
        ArrangePanels(Width);
        SizeChanged += (_, args) => ArrangePanels(args.NewSize.Width);
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape) return;
            args.Handled = true;
            if (_search.IsKeyboardFocused && _search.Text.Length != 0) _search.Clear();
            else Close();
        };
        Loaded += async (_, _) => await LoadHistoryAsync();
        Closing += ConfirmClose;
        Closed += (_, _) => { _closed = true; _operation?.Cancel(); };
        Filter();
    }

    internal void ApplyTitleTheme() => Services.WindowTitleBarThemeService.Apply(this,
        TryFindResource("WindowBackgroundBrush") is System.Windows.Media.SolidColorBrush brush && brush.Color.R < 128);

    private string T(string suffix, params object[] values)
    {
        var text = _text("Stand." + suffix);
        return values.Length == 0 ? text : string.Format(text, values);
    }

    private static TextBlock Label(string text, double size = 15, bool bold = false, bool muted = false, double top = 0)
    {
        var block = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontSize = size,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, Margin = new(0, top, 0, 7) };
        block.SetResourceReference(TextBlock.ForegroundProperty, muted ? "TextSecondaryBrush" : "TextPrimaryBrush");
        return block;
    }

    private static Border Card(UIElement content)
    {
        var card = new Border { Child = content, CornerRadius = new(10), BorderThickness = new(1), Padding = new(16) };
        card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        return card;
    }

    private static Button Command(string id, string label, bool primary = false)
    {
        var button = new Button { Content = label, Margin = new(4), Padding = new(14, 6, 14, 6),
            Height = double.NaN, MinHeight = 38, MinWidth = 75 };
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        AutomationProperties.SetName(button, label);
        AutomationProperties.SetAutomationId(button, "Stand." + id);
        return button;
    }

    private static Button Choice(string id, string title, string subtitle, bool selected)
    {
        var button = Command(id, title + " · " + subtitle);
        var label = new StackPanel { Width = 220 };
        label.Children.Add(Label(title, 14, true));
        var sub = Label(subtitle, 13, muted: true);
        sub.Margin = new(0);
        label.Children.Add(sub);
        button.Content = label;
        button.Margin = new(0, 3, 0, 3);
        button.Padding = new(8, 9, 8, 9);
        if (selected)
        {
            button.SetResourceReference(BackgroundProperty, "StepBadgeBrush");
            button.SetResourceReference(BorderBrushProperty, "AccentBrush");
            button.BorderThickness = new(2);
        }
        return button;
    }

    private void Filter()
    {
        var query = _search.Text.Trim();
        var options = StandService.Cases.Where(c => query.Contains('@')
            ? string.Equals(c.Code, query, StringComparison.OrdinalIgnoreCase)
            : c.Code.Contains(query, StringComparison.OrdinalIgnoreCase) ||
              _text(c.Key + ".Title").Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray();
        SelectCase(options, options.FirstOrDefault());
    }

    private void SelectCase(IReadOnlyList<StandCase> options, StandCase? selected, StandResult? result = null)
    {
        _selected = selected;
        _result = result;
        _choices.Children.Clear();
        _message.Text = "";
        foreach (var item in options)
        {
            var button = Choice("Case." + item.Code, _text(item.Key + ".Title"), item.Code, item == selected);
            button.Click += (_, _) =>
            {
                SelectCase(options, item);
                _review.BringIntoView();
            };
            _choices.Children.Add(button);
        }
        if (options.Count == 0)
        {
            var clear = Command("Reset", T("Clear"));
            clear.Click += (_, _) => _search.Clear();
            _choices.Children.Add(clear);
        }
        Present();
        UpdateActions();
    }

    private void Present(StandResult? previous = null)
    {
        _details.Children.Clear();
        if (_result is { } result) PresentResult(result, previous);
        if (_selected is not { } item)
        {
            _details.Children.Add(Label(T("NoRevision"), 16, true));
            return;
        }
        _details.Children.Add(Label(item.Code + "   ·   " + T("Fixed"), 14, muted: true));
        _details.Children.Add(Label(_text(item.Key + ".Title"), 21, true));
        _details.Children.Add(Label(_text(item.Key + ".Detail")));
        _details.Children.Add(Label(T("Requirements"), 15, true, top: 8));
        _details.Children.Add(Label(_text(item.Key + ".Requirements"), muted: true));
        _details.Children.Add(Label(T("Steps"), 15, true, top: 8));
        var index = 0;
        IReadOnlyList<StandCase> groups = item.Code == StandService.Suite ? StandService.SuiteCases : [item];
        foreach (var group in groups)
        {
            if (groups.Count > 1) _details.Children.Add(Label(group.Code + " · " + _text(group.Key + ".Title"), 14, true, top: 6));
            foreach (var step in group.Steps) _details.Children.Add(Label($"{++index}.  {Step(step)}"));
        }
        _details.Children.Add(Label(T("Privacy"), 13, muted: true, top: 12));
    }
}
