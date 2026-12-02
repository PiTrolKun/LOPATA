using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Label = System.Windows.Controls.Label;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private const string ProjectHubPrefix = "ThrowingGames.ProjectHub.";
    private bool _projectHubUnlocked;
    private DockPanel? _projectHub;
    private StackPanel? _projectHubActions;
    private ScrollViewer? _projectHubStepsScroll;
    private StackPanel? _projectHubSteps;
    private ContentControl? _projectOverview;
    private TextBlock? _projectHubStatus;
    private Label? _projectHubStepsLabel;
    private ThrowingGameAudioControl? _audioWorkspace;
    private ThrowingGameStartEditor? _startScreenEditor;
    private ThrowingGameExportControl? _exportEditor;
    private Button? _launchGame;
    private Button? _exportGame;
    private Button? _showProjectOverview;
    private WorldStage[]? _listedStages;
    private readonly List<Button> _projectHubStepButtons = [];
    private string? _projectHubStatusKey;

    private FrameworkElement CreateProjectHub()
    {
        var settings = new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        };
        Resources["SettingsActionButtonStyle"] = settings["SettingsActionButtonStyle"];

        var hub = new DockPanel { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(hub, ProjectHubPrefix + "Navigation");
        _projectHub = hub;

        _projectHubActions = new StackPanel();
        _launchGame = CreateHubButton("Launch", OpenStartScreen);
        _exportGame = CreateHubButton("Export");
        _exportGame.Click += async (_, _) => await NavigateFromProjectHubAsync(Array.IndexOf(_stages, WorldStage.Export));
        _projectHubActions.Children.Add(_launchGame);
        _projectHubActions.Children.Add(_exportGame);
        DockPanel.SetDock(_projectHubActions, Dock.Top);
        hub.Children.Add(_projectHubActions);

        _projectHubStatus = HubText();
        _projectHubStatus.Margin = new Thickness(0, 0, 0, 8);
        _projectHubStatus.Visibility = Visibility.Collapsed;
        AutomationProperties.SetAutomationId(_projectHubStatus, ProjectHubPrefix + "Status");
        AutomationProperties.SetLiveSetting(_projectHubStatus, AutomationLiveSetting.Polite);
        DockPanel.SetDock(_projectHubStatus, Dock.Top);
        hub.Children.Add(_projectHubStatus);

        _showProjectOverview = CreateHubButton("Overview", ShowProjectOverview);
        _showProjectOverview.Margin = new Thickness(0, 8, 0, 0);
        DockPanel.SetDock(_showProjectOverview, Dock.Bottom);
        hub.Children.Add(_showProjectOverview);

        _projectHubSteps = new StackPanel();
        _projectHubStepsScroll = new ScrollViewer
        {
            Content = _projectHubSteps,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        AutomationProperties.SetAutomationId(_projectHubStepsScroll, ProjectHubPrefix + "Steps");
        _projectHubStepsLabel = new Label { Target = _projectHubStepsScroll, Padding = new Thickness(0, 0, 0, 4) };
        _projectHubStepsLabel.SetResourceReference(ForegroundProperty, "TextSecondaryBrush");
        _projectHubStepsLabel.SetResourceReference(FontSizeProperty, "UiSmallFontSize");
        DockPanel.SetDock(_projectHubStepsLabel, Dock.Top);
        hub.Children.Add(_projectHubStepsLabel);
        hub.Children.Add(_projectHubStepsScroll);
        return hub;
    }

    private FrameworkElement CreateAudioWorkspace()
    {
        var music = new ThrowingGameMusicControl(_store!, _project!.Id, _localize, RefreshGameMusic);
        music.BusyChanged += UpdateRefinementControls;
        return _audioWorkspace = new ThrowingGameAudioControl(
            _world!.Settings.Perspective == ThrowingGamePerspective.Side, _localize, music, _store!, _project!.Id);
    }

    private void RefreshProjectHub()
    {
        if (_projectHub is null) return;
        _projectHub.Visibility = _projectHubUnlocked ? Visibility.Visible : Visibility.Collapsed;
        if (!_projectHubUnlocked) return;

        if (!ReferenceEquals(_listedStages, _stages))
        {
            _listedStages = _stages;
            _projectHubStepButtons.Clear();
            _projectHubSteps!.Children.Clear();
            AddStep(-1, "World");
            for (var index = 0; index < _stages.Length; index++)
                if (_stages[index] != WorldStage.Export) AddStep(index, _stages[index].ToString());
            ConfigureProjectHub();
        }

        var canNavigate = !_restoringStep && !IsStageBusy;
        var overviewOpen = _projectOverview?.Visibility == Visibility.Visible;
        _showProjectOverview!.IsEnabled = canNavigate && !overviewOpen;
        _launchGame!.IsEnabled = canNavigate;
        _exportGame!.IsEnabled = canNavigate && _stages.Contains(WorldStage.Export);
        _exportGame.FontWeight = _stageIndex >= 0 && _stages[_stageIndex] == WorldStage.Export && !overviewOpen
            ? FontWeights.SemiBold : FontWeights.Normal;
        for (var index = 0; index < _projectHubStepButtons.Count; index++)
        {
            var button = _projectHubStepButtons[index];
            var step = index - 1;
            var current = step == _stageIndex && !overviewOpen;
            button.IsEnabled = canNavigate;
            button.FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal;
            button.SetResourceReference(BorderBrushProperty, current ? "AccentBrush" : "LineBrush");
            AutomationProperties.SetItemStatus(button, current ? _localize(ProjectHubPrefix + "Current") : string.Empty);
        }

        void AddStep(int index, string name)
        {
            var button = CreateHubButton("Step." + name, compact: true);
            button.Click += async (_, _) => await NavigateFromProjectHubAsync(index);
            _projectHubStepButtons.Add(button);
            _projectHubSteps!.Children.Add(button);
        }
    }

    private void ConfigureProjectHub()
    {
        if (_projectHub is null) return;
        SetHubLabel(_launchGame!, _localize(ProjectHubPrefix + "Launch"));
        SetHubLabel(_exportGame!, _localize(ProjectHubPrefix + "Export"));
        SetHubLabel(_showProjectOverview!, _localize(ProjectHubPrefix + "Overview"));
        _projectHubStepsLabel!.Content = _localize(ProjectHubPrefix + "Steps");
        for (var i = 0; i < _projectHubStepButtons.Count; i++)
            SetHubLabel(_projectHubStepButtons[i], _localize(StageTitle(i - 1)));
        _audioWorkspace?.Configure(_localize);
        _startScreenEditor?.Configure(_localize);
        _exportEditor?.Configure(_localize);
        if (_projectHubStatusKey is not null) _projectHubStatus!.Text = _localize(ProjectHubPrefix + _projectHubStatusKey);
        if (_projectOverview?.Visibility == Visibility.Visible) _projectOverview.Content = CreateProjectOverview();
    }

    private string StageTitle(int index)
    {
        if (index < 0) return "ThrowingGames.World.Title";
        var side = _world!.Settings.Perspective == ThrowingGamePerspective.Side;
        return _stages[index] switch
        {
            WorldStage.Layout => ProjectHubPrefix + "Layout",
            WorldStage.Refine => "ThrowingGames.World.RefineWithAi",
            WorldStage.Collision when side => "ThrowingGames.SideCollision.Title",
            WorldStage.Stand => ProjectHubPrefix + "ObjectPlacement",
            WorldStage.Camera when side => "ThrowingGames.Camera.SideTitle",
            WorldStage.Audio => ProjectHubPrefix + "Audio",
            WorldStage.StartScreen => ThrowingGameStartMenu.Prefix + "Title",
            var stage => $"ThrowingGames.{stage}.Title"
        };
    }

    private void ShowHubStatus(string? key)
    {
        _projectHubStatusKey = key;
        _projectHubStatus!.Text = key is null ? string.Empty : _localize(ProjectHubPrefix + key);
        _projectHubStatus.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private Button CreateHubButton(string name, Action? clicked = null, bool compact = false)
    {
        var button = CreateButton(ProjectHubPrefix + name, clicked);
        button.SetResourceReference(StyleProperty, "SettingsActionButtonStyle");
        button.HorizontalContentAlignment = HorizontalAlignment.Left;
        button.Padding = new Thickness(8, compact ? 4 : 7, 8, compact ? 4 : 7);
        button.MinHeight = compact ? 28 : 34;
        button.Margin = new Thickness(0, 0, 4, 4);
        button.SetResourceReference(FontSizeProperty, "UiSmallFontSize");
        return button;
    }

    private static void SetHubLabel(Button button, string text)
    {
        button.Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(button, text);
    }

    private static TextBlock HubText(bool heading = false)
    {
        var text = new TextBlock { TextWrapping = TextWrapping.Wrap };
        text.SetResourceReference(TextBlock.ForegroundProperty, heading ? "TextPrimaryBrush" : "TextSecondaryBrush");
        text.SetResourceReference(TextBlock.FontSizeProperty, heading ? "UiSectionFontSize" : "UiSmallFontSize");
        if (heading) text.FontWeight = FontWeights.SemiBold;
        return text;
    }
}
