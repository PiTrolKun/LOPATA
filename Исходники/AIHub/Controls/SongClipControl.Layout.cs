using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.SongClip;
using Button = System.Windows.Controls.Button;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Orientation = System.Windows.Controls.Orientation;

namespace AIHub.Controls;

public sealed partial class SongClipControl
{
    private void Build()
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SongClipUltraResources.xaml", UriKind.Relative)
        });
        var root = new Grid(); Content = root;
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        root.RowDefinitions.Add(new());
        root.RowDefinitions.Add(new() { Height = GridLength.Auto });
        var header = new StackPanel(); root.Children.Add(header);
        var title = Label("Title"); title.FontSize = 24; title.FontWeight = FontWeights.SemiBold;
        var heading = new DockPanel { LastChildFill = true };
        var choices = new WrapPanel { HorizontalAlignment = System.Windows.HorizontalAlignment.Right };
        choices.Children.Add(_screenwriterToggle);
        DockPanel.SetDock(choices, Dock.Right);
        heading.Children.Add(choices);
        heading.Children.Add(title);
        heading.Children.Add(BuildUltraToggle());
        header.Children.Add(heading);
        _screenwriterToggle.SetResourceReference(ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(_screenwriterToggle, "SongClip.Screenwriter.Toggle");
        _screenwriterToggle.Click += async (_, _) => await ToggleScreenwriterAsync();
        var projects = new DockPanel { LastChildFill = true, Margin = new(2, 0, 2, 6) };
        header.Children.Add(projects);
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        title.SetBinding(WidthProperty, new System.Windows.Data.Binding(nameof(ActualWidth)) { Source = actions });
        // Measure the unscaled ULTRA control, as the Viewbox
        // itself can shrink to zero between the title and the options in a narrow window.
        void FitHeading(object sender, SizeChangedEventArgs args)
        {
            double needed = actions.ActualWidth + title.Margin.Left + title.Margin.Right
                + _ultraToggle.DesiredSize.Width + choices.DesiredSize.Width;
            DockPanel.SetDock(choices, needed > heading.ActualWidth ? Dock.Bottom : Dock.Right);
        }
        heading.SizeChanged += FitHeading;
        actions.SizeChanged += FitHeading;
        choices.SizeChanged += FitHeading;
        _ultraToggle.SizeChanged += FitHeading;
        projects.Children.Add(actions);
        _newProject = Button("New", () => { if (_busy || _openingScreenwriter || !Checkpoint()) return; _project = FreshProject(); LoadFields(); }, "New");
        actions.Children.Add(_newProject);
        actions.Children.Add(Button("Projects", Manage, "Projects"));
        _pinProject = Button("Pin", TogglePin, "Pin");
        actions.Children.Add(_pinProject);
        _name.Margin = new(8, 3, 3, 3); _name.VerticalContentAlignment = VerticalAlignment.Center;
        _name.ToolTip = _l("SongClip.ProjectName");
        AutomationProperties.SetAutomationId(_name, "SongClip.ProjectName");
        AutomationProperties.SetName(_name, _l("SongClip.ProjectName")); projects.Children.Add(_name);

        var navigation = new StackPanel { Orientation = Orientation.Horizontal, Margin = new(2, 6, 2, 0) };
        var workspace = new Grid();
        var strip = BuildStrip();
        Grid.SetIsSharedSizeScope(workspace, true);
        foreach (var width in new[] { 15d, 14d, 26d, 13d, 32d })
            workspace.ColumnDefinitions.Add(new() { Width = new(width, GridUnitType.Star) });
        workspace.ColumnDefinitions[3].MinWidth = 220;
        workspace.RowDefinitions.Add(new() { Height = new(4, GridUnitType.Star) });
        workspace.RowDefinitions.Add(new() { Height = GridLength.Auto });
        workspace.RowDefinitions.Add(new() { Height = new(5, GridUnitType.Star) });
        var viewport = new ScrollViewer { Content = workspace, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, CanContentScroll = false };
        AutomationProperties.SetAutomationId(viewport, "SongClip.WorkspaceScroll");
        Grid.SetRow(viewport, 1); root.Children.Add(viewport); _screenwriterViewport = viewport;
        // A ScrollViewer measures in the scroll direction with an infinite constraint.
        // Size the grid from the actual client area in DIPs on the current monitor.
        var fit = new ScaleTransform();
        var headerFit = new ScaleTransform();
        header.LayoutTransform = headerFit;
        workspace.LayoutTransform = fit;
        viewport.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        viewport.SizeChanged += (_, _) => FitWorkspace();
        viewport.ScrollChanged += (_, e) =>
        {
            if (e.OriginalSource == viewport && (e.ViewportWidthChange != 0 || e.ViewportHeightChange != 0)) FitWorkspace();
        };
        viewport.Loaded += (_, _) => FitWorkspace();
        title.SizeChanged += (_, _) => FitWorkspace();
        void FitWorkspace()
        {
            var width = viewport.ViewportWidth;
            var height = viewport.ViewportHeight;
            if (!(width > 0 && height > 0)) return;
            var bodyFont = TryFindResource("UiBodyFontSize") is double size ? size : 14;
            var scale = Math.Clamp(bodyFont / 14, 1, 1.6);
            var compact = height < 590 * scale || width < 1380 * scale;
            headerFit.ScaleX = headerFit.ScaleY = Math.Clamp(Math.Min(root.ActualWidth / (1020 * scale),
                root.ActualHeight / (560 * scale)), Math.Max(.72, .86 / scale), 1);
            var designHeight = 486 + 360 * (scale - 1);
            var zoom = Math.Min(1, Math.Min(width / (1280 * scale), Math.Max(.80 / scale, height / designHeight)));
            fit.ScaleX = fit.ScaleY = zoom;
            workspace.Width = Math.Floor(width / zoom);
            workspace.Height = Math.Max(designHeight - 1, Math.Floor(height / zoom));
            if (width < 1010 && height < 430) workspace.Height = Math.Max(workspace.Height, 460 / zoom);
            workspace.ColumnDefinitions[3].MinWidth = 220 * scale;
            var firstColumn = Math.Min(width * .15, (width - 220 * scale * zoom) * 15 / 87);
            strip.Margin = new(Math.Max(6, firstColumn - navigation.ActualWidth - 36), 5, 6, 0);
            strip.MaxWidth = Math.Max(268, firstColumn * 40 / 15 + 102);
            FitInspectionButtons(width / scale);
            foreach (var panel in workspace.Children.OfType<Border>())
            {
                panel.Padding = compact ? new(6, 4, 6, 4) : new(10);
                panel.Margin = compact ? new(4, 2, 4, 2) : new(5);
            }
            if (height >= designHeight * zoom && viewport.VerticalOffset > 0) viewport.ScrollToTop();
        }

        Multiline(_lyrics, "Lyrics"); Multiline(_timings, "Timings"); Multiline(_prompt, "Prompt");
        Place(WorkspacePanel("Lyrics", WithHeading("Lyrics", _lyrics)), 0, 0);
        Place(BuildReferencePanel(), 1, 0);
        Place(BuildParametersPanel(), 2, 0, 3);
        var references = BuildReferenceActions();
        Place(CommandRows(SongInput("ImportSong", () => _ = ImportSong()),
            SongInput("ImportExternalSong", () => _ = ImportSong(external: true))), 0, 1);
        Place(CommandRows(references.Add, references.Pick), 1, 1);
        Place(CommandRows(Label("Model"), BuildModelSelection()), 2, 1);
        Place(CommandRows(null, BuildGenerationActions()), 3, 1);
        var timingHeader = new StackPanel(); timingHeader.Children.Add(Label("Timings"));
        timingHeader.Children.Add(Button("ImportLrc", ImportLrc, "ImportLrc"));
        var timings = new DockPanel(); DockPanel.SetDock(timingHeader, Dock.Top);
        timings.Children.Add(timingHeader); timings.Children.Add(BuildTimingSurface());
        Place(WorkspacePanel("Timings", timings), 0, 2);
        Place(BuildPreviewPanel(), 1, 2, 2);
        _results.SetResourceReference(StyleProperty, "SongClipResults");
        AutomationProperties.SetAutomationId(_results, "SongClip.Results");
        Place(WorkspacePanel("Results", WithHeading("Results", _results)), 3, 2);
        Place(BuildOutputPanel(), 4, 1, 1, 2);

        navigation.Children.Add(Button("Back", () => _ = NavigateScreenwriterAsync(home: false), "Back"));
        navigation.Children.Add(Button("Home", () => _ = NavigateScreenwriterAsync(home: true), "Home"));
        var footer = new DockPanel();
        var generationSettings = BuildGenerationSettingsButton();
        DockPanel.SetDock(generationSettings, Dock.Right); footer.Children.Add(generationSettings);
        DockPanel.SetDock(navigation, Dock.Left);
        footer.Children.Add(navigation);
        strip.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
        footer.Children.Add(BuildInspectionStrip(strip));
        Grid.SetRow(footer, 2); root.Children.Add(footer);
        Button SongInput(string key, Action run)
        {
            var button = Button(key, run, key);
            button.Content = new TextBlock { Text = _l("SongClip." + key), TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center };
            return button;
        }
        void Place(FrameworkElement element, int column, int row, int columns = 1, int rows = 1)
        {
            Grid.SetColumn(element, column); Grid.SetRow(element, row);
            Grid.SetColumnSpan(element, columns); Grid.SetRowSpan(element, rows); workspace.Children.Add(element);
        }
    }

    private Border WorkspacePanel(string id, UIElement child)
    {
        var panel = Panel(child); AutomationProperties.SetAutomationId(panel, "SongClip.Layout." + id); return panel;
    }

    private DockPanel WithHeading(string key, UIElement child)
    {
        var panel = new DockPanel(); var heading = Label(key); heading.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(heading, Dock.Top); panel.Children.Add(heading); panel.Children.Add(child); return panel;
    }

    private FrameworkElement BuildModelSelection()
    {
        var panel = new DockPanel();
        var download = _modelDownload = Button("Components", OpenComponents, "Components");
        download.ToolTip = download.Content; download.Content = "↓"; download.Width = 42;
        AutomationProperties.SetName(download, _l("SongClip.Components"));
        DockPanel.SetDock(download, Dock.Right); panel.Children.Add(download);
        _ultraRetry = Button("Ultra.Retry", () => _ = PrepareUltraAsync(enter: false), "Ultra.Retry");
        DockPanel.SetDock(_ultraRetry, Dock.Right);
        panel.Children.Add(_ultraRetry);
        AutomationProperties.SetAutomationId(_model, "SongClip.Model");
        AutomationProperties.SetName(_model, _l("SongClip.Model"));
        _model.ToolTip = _l("SongClip.BundleSizeHint");
        _model.Padding=new(10,7,10,7); _model.HorizontalContentAlignment=System.Windows.HorizontalAlignment.Left;
        _model.Click+=(_,_)=>OpenModelPicker();
        panel.Children.Add(_model); return panel;
    }

    private static Grid CommandRows(FrameworkElement? first, FrameworkElement second)
    {
        var grid = new Grid { Margin = new(5, 2, 5, 2) };
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto, SharedSizeGroup = "SongClipCommandsUpper" });
        grid.RowDefinitions.Add(new() { Height = GridLength.Auto, SharedSizeGroup = "SongClipCommandsLower" });
        if (first is not null) grid.Children.Add(first);
        Grid.SetRow(second, 1);
        grid.Children.Add(second);
        return grid;
    }

    private FrameworkElement BuildGenerationActions()
    {
        var panel = new Grid();
        panel.ColumnDefinitions.Add(new()); panel.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        panel.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
        _generate = Button("Start", () => _ = StartFromWorkspaceAsync(), "Generate");
        _generate.Background = new SolidColorBrush(Color.FromRgb(31, 134, 73)); _generate.Foreground = Brushes.White;
        _generate.Content = new TextBlock { Text = _l("SongClip.Start"), TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center, Foreground = Brushes.White };
        AutomationProperties.SetName(_generate, _l("SongClip.Start")); panel.Children.Add(_generate);
        _pause = Button("Pause", () => _ = PauseResume(), "Pause"); _pause.Content = "Ⅱ";
        _pause.Background = Brushes.DimGray; _pause.Foreground = Brushes.White; _pause.Padding = new(8); _pause.MinWidth = 36;
        _pause.ToolTip = _l("SongClip.Pause"); AutomationProperties.SetName(_pause, _l("SongClip.Pause"));
        Grid.SetColumn(_pause, 1); panel.Children.Add(_pause);
        _stop = Button("Stop", StopGeneration, "Stop");
        _stop.Content = "⛔"; _stop.Background = Brushes.Firebrick; _stop.Foreground = Brushes.White; _stop.Padding = new(8); _stop.MinWidth = 36;
        _stop.ToolTip = _l("SongClip.Stop"); Grid.SetColumn(_stop, 2); panel.Children.Add(_stop); return panel;
    }
}
