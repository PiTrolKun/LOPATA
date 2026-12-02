using System.Windows;
using System.Windows.Controls;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using RadioButton = System.Windows.Controls.RadioButton;
using TabControl = System.Windows.Controls.TabControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameCalibrationControl
{
    private static readonly ThrowingGameGravityOrientation LevelGravity = new();
    private TabControl? _topTabs;
    private TabItem _gravityTab = null!;
    private TabItem _mannequinTab = null!;
    private TabItem _standTab = null!;
    private ThrowingGameTopCalibrationViewport _gravityView = null!;
    private ThrowingGameTopCalibrationViewport _mannequinView = null!;
    private AxisControl _gravityPitch = null!;
    private AxisControl _gravityRoll = null!;
    private Button _gravityReset = null!;
    private RadioButton _gravityFront = null!;
    private RadioButton _gravityAcross = null!;
    private readonly TextBlock _gravityHelp = CalibrationNote();
    private readonly TextBlock _mannequinHelp = CalibrationNote();
    private readonly TextBlock _gravityUnavailable = CalibrationNote();
    private readonly TextBlock _mannequinUnavailable = CalibrationNote();
    private bool _syncingGravity;
    private TabItem? _setupTab;
    private bool? _projectStandStage;

    private ThrowingGameGravityOrientation TopGravity => Pose.Gravity ?? LevelGravity;
    private bool StandActive => _topTabs is null || _topTabs.SelectedItem == _standTab;

    internal void SetProjectStandStage(bool stand)
    {
        if (_topTabs is null || _projectStandStage == stand) return;
        _projectStandStage = stand;
        if (stand && _topTabs.SelectedItem is TabItem selected && selected != _standTab)
            _setupTab = selected;

        var setupVisibility = stand ? Visibility.Collapsed : Visibility.Visible;
        if (stand) _standTab.Visibility = Visibility.Visible;
        _gravityTab.Visibility = _mannequinTab.Visibility = setupVisibility;
        _topTabs.SelectedItem = stand ? _standTab : _setupTab ?? _gravityTab;
        if (!stand) _standTab.Visibility = Visibility.Collapsed;
    }

    private TabControl BuildTopTabs(ResourceDictionary styles, FrameworkElement adjustments, FrameworkElement stand)
    {
        _gravityView = new(mannequin: false) { MinHeight = 235 };
        _mannequinView = new(mannequin: true) { MinHeight = 235 };
        SetId(_gravityView, "GravityViewport");
        SetId(_mannequinView, "MannequinViewport");
        _mannequinView.FootPicked += PlaceFeet;

        var sliderStyle = (Style)styles[typeof(Slider)];
        const double maximum = ThrowingGameGravityOrientation.MaximumTilt;
        _gravityPitch = new("GravityPitch", sliderStyle, -maximum, maximum);
        _gravityRoll = new("GravityRoll", sliderStyle, -maximum, maximum);
        _gravityPitch.Slider.ValueChanged += GravityChanged;
        _gravityRoll.Slider.ValueChanged += GravityChanged;
        _gravityReset = new Button
        {
            Style = (Style)styles["SettingsActionButtonStyle"], VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8)
        };
        SetId(_gravityReset, "GravityReset");
        _gravityReset.Click += (_, _) => ApplyPose(Pose with { Gravity = null });
        var angles = new WrapPanel();
        angles.Children.Add(_gravityPitch.Panel);
        angles.Children.Add(_gravityRoll.Panel);
        angles.Children.Add(_gravityReset);

        _gravityFront = GravityViewChoice("GravityFront", true);
        _gravityAcross = GravityViewChoice("GravityAcross", false);
        _gravityFront.Checked += (_, _) => _gravityView.SetAcross(false);
        _gravityAcross.Checked += (_, _) => _gravityView.SetAcross(true);
        var views = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        views.Children.Add(_gravityFront);
        views.Children.Add(_gravityAcross);
        var gravityTools = new StackPanel();
        gravityTools.Children.Add(_gravityHelp);
        gravityTools.Children.Add(angles);
        gravityTools.Children.Add(views);
        gravityTools.Children.Add(_gravityUnavailable);
        var mannequinTools = new StackPanel();
        mannequinTools.Children.Add(_mannequinHelp);
        mannequinTools.Children.Add(adjustments);
        mannequinTools.Children.Add(_mannequinUnavailable);

        var tabStyle = CreateTopTabStyle();
        _gravityTab = Tab("GravityTab", WithHeader(gravityTools, _gravityView));
        _mannequinTab = Tab("MannequinTab", WithHeader(mannequinTools, _mannequinView));
        _standTab = Tab("StandTab", stand);
        _topTabs = new TabControl { Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(8) };
        _topTabs.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "PanelBrush");
        _topTabs.SetResourceReference(System.Windows.Controls.Control.BorderBrushProperty, "LineBrush");
        SetId(_topTabs, "Tabs");
        _topTabs.Items.Add(_gravityTab);
        _topTabs.Items.Add(_mannequinTab);
        _topTabs.Items.Add(_standTab);
        _topTabs.SelectedItem = _gravityTab;
        _topTabs.SelectionChanged += TopTabChanged;
        return _topTabs;

        TabItem Tab(string id, FrameworkElement content)
        {
            var tab = new TabItem { Content = content, Style = tabStyle };
            SetId(tab, id);
            return tab;
        }
    }

    private void ConfigureTopTabs(Func<string, string> localize)
    {
        if (_topTabs is null) return;
        _gravityTab.Header = localize(Prefix + "GravityTab");
        _mannequinTab.Header = localize(Prefix + "MannequinTab");
        _standTab.Header = localize(Prefix + "StandTab");
        _gravityPitch.Configure(localize);
        _gravityRoll.Configure(localize);
        _gravityReset.Content = localize(Prefix + "GravityReset");
        _gravityFront.Content = localize(Prefix + "GravityFront");
        _gravityAcross.Content = localize(Prefix + "GravityAcross");
        _gravityHelp.Text = localize(Prefix + "GravityHelp");
        _mannequinHelp.Text = localize(Prefix + "MannequinHelp");
        _gravityUnavailable.Text = localize(Prefix + "GravityNoSurface");
        _mannequinUnavailable.Text = localize(Prefix + "MannequinNoSurface");
    }

    private void GravityChanged(object sender, RoutedPropertyChangedEventArgs<double> args)
    {
        if (_syncingGravity) return;
        var gravity = new ThrowingGameGravityOrientation(_gravityPitch.Slider.Value, _gravityRoll.Slider.Value);
        ApplyPose(Pose with { Gravity = gravity == LevelGravity ? null : gravity });
    }

    private void RefreshTopViews()
    {
        if (_topTabs is null) return;
        var gravity = TopGravity;
        _syncingGravity = true;
        _gravityPitch.Slider.Value = gravity.Pitch;
        _gravityRoll.Slider.Value = gravity.Roll;
        _syncingGravity = false;
        _gravityPitch.ShowAngle(gravity.Pitch);
        _gravityRoll.ShowAngle(gravity.Roll);

        var mesh = _trialSurface?.Mesh;
        var available = mesh is { TriangleCount: > 0 };
        _gravityPitch.Slider.IsEnabled = _gravityRoll.Slider.IsEnabled = available;
        _gravityFront.IsEnabled = _gravityAcross.IsEnabled = available;
        _gravityReset.IsEnabled = available && gravity != LevelGravity;
        _gravityUnavailable.Visibility = _mannequinUnavailable.Visibility =
            available ? Visibility.Collapsed : Visibility.Visible;
        _gravityHelp.Visibility = _mannequinHelp.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        _gravityView.Visibility = _mannequinView.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
        _gravityView.SetScene(mesh, gravity.SceneToLevel);
        _mannequinView.SetScene(mesh, gravity.SceneToLevel);
        if (available)
            _mannequinView.SetMannequin(Pose, ThrowingGameCalibrationProjection.MannequinRotation(Pose), _trialSurface!.Scale * .15);
    }

    private void TopTabChanged(object sender, SelectionChangedEventArgs args)
    {
        if (args.Source != _topTabs) return;
        if (StandActive)
        {
            QueueDirectedPreview();
            StartTrialTimer();
        }
        else
        {
            _directedTimer.Stop();
            _trialTimer.Stop();
        }
    }

    private static DockPanel WithHeader(UIElement header, UIElement content)
    {
        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(content);
        return root;
    }

    private static TextBlock CalibrationNote()
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        return text;
    }

    private static RadioButton GravityViewChoice(string id, bool selected)
    {
        var choice = new RadioButton { IsChecked = selected, Margin = new Thickness(0, 0, 16, 0) };
        choice.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextPrimaryBrush");
        SetId(choice, id);
        return choice;
    }

    private static Style CreateTopTabStyle()
    {
        var frame = new FrameworkElementFactory(typeof(Border), "Frame");
        frame.SetValue(Border.PaddingProperty, new Thickness(16, 8, 16, 8));
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(6, 6, 0, 0));
        frame.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        frame.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        var header = new FrameworkElementFactory(typeof(ContentPresenter));
        header.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        frame.AppendChild(header);
        var template = new ControlTemplate(typeof(TabItem)) { VisualTree = frame };
        var selected = new Trigger { Property = TabItem.IsSelectedProperty, Value = true };
        selected.Setters.Add(new Setter(Border.BackgroundProperty, new DynamicResourceExtension("AccentBrush"), "Frame"));
        selected.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty, System.Windows.Media.Brushes.White));
        template.Triggers.Add(selected);
        var style = new Style(typeof(TabItem));
        style.Setters.Add(new Setter(System.Windows.Controls.Control.ForegroundProperty, new DynamicResourceExtension("TextPrimaryBrush")));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0)));
        style.Setters.Add(new Setter(System.Windows.Controls.Control.TemplateProperty, template));
        return style;
    }
}
