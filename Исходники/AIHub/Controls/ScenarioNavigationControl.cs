using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AIHub.Services;
using Button = System.Windows.Controls.Button;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls;

/// <summary>Navigation presentation only; existing scenario handlers own project/model lifecycles.</summary>
public sealed partial class ScenarioNavigationControl : UserControl
{
    private Func<string, string> _localize = key => key;
    private readonly ContentControl _historyHost = new();
    public ScenarioTagCloudControl TagCloud { get; } = new();
    private Grid? _directionBody;
    private ScrollViewer? _scenarioScroll;
    private string? _tagReturnDirection;
    private UniformGrid? _tiles;
    public string? SelectedDirectionId { get; private set; }
    public bool IsSandboxLanding { get; private set; }
    internal bool IsNeuroConstructor { get; private set; }
    internal NeuroConstructorControl? NeuroConstructorPage { get; private set; }
    public string? PlaceholderScenarioId { get; private set; }
    public VideoPreparationControl? VideoPreparation { get; private set; }
    public bool IsVideoPreparation { get; private set; }
    public SongClipControl? SongClip { get; private set; }
    public bool IsSongClip { get; private set; }
    internal ShortsControl? Shorts { get; private set; }
    internal bool IsShorts { get; private set; }
    internal Func<bool>? PrepareShorts { get; set; }
    internal Func<CharacterCards.CharacterCardsControl>? OpenCards { get; set; }
    internal CharacterCards.CharacterCardsControl? CardsWorkspace { get; private set; }
    internal bool IsCharacterCards { get; private set; }
    internal Func<bool, VisualScenario.VisualScenarioControl?>? OpenVisualWorkspace { get; set; }
    internal VisualScenario.VisualScenarioControl? VisualWorkspace { get; private set; }
    internal bool IsVisualScenario { get; private set; }
    private ImageLayers.ImageLayersControl? _imageLayers;
    internal bool IsImageLayers => _imageLayers is not null && ReferenceEquals(Content, _imageLayers);
    public event Action<SongClipControl>? SongClipCreated;
    public LetItOutChatControl? LetItOutChat { get; private set; }
    public bool IsLetItOutChat { get; private set; }
    public event Action<LetItOutChatControl>? LetItOutChatCreated;
    public bool IsHome => SelectedDirectionId is null;
    internal SpeechAssets.SpeechAssetsControl? SpeechAssetsView { get; private set; }
    internal bool IsSpeechAssets { get; private set; }
    private void LeaveSpeechAssets()
    {
        if (IsSpeechAssets && SpeechAssetsView is { } view) _ = view.LeaveScenarioAsync();
        IsSpeechAssets = false;
    }
    internal SpeechAssets.SpeechAssetsControl ShowSpeechAssets(System.Windows.Window owner)
    {
        SpeechAssetsView ??= new(owner, _localize);
        IsSpeechAssets = true; SelectedDirectionId = ScenarioNavigationCatalog.Utilities;
        Content = SpeechAssetsView; SpeechAssetsView.EnterScenario(); StateChanged?.Invoke(); return SpeechAssetsView;
    }
    public event Action<string>? ScenarioRequested;
    public event Action? StateChanged;
    public event Action<VideoPreparationControl>? VideoPreparationCreated;

    public ScenarioNavigationControl()
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/ScenarioNavigationResources.xaml", UriKind.Relative)
        });
        SizeChanged += (_, _) => UpdateColumns();
        TagCloud.DescriptionRequested += ShowTagDescription;
        Render();
    }

    public void Configure(Func<string, string> localize)
    {
        _localize = localize;
        TagCloud.Configure(localize);
        Render();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        if (oldContent is Collages.CollageWorkspace && !ReferenceEquals(oldContent, newContent))
            LeaveCollage();
        if (oldContent is NeuroConstructorControl && !ReferenceEquals(oldContent, newContent))
            IsNeuroConstructor = false;
        if (oldContent is VisualConstructor.ConstructorEditor && !ReferenceEquals(oldContent, newContent))
            IsVisualConstructor = false;
        base.OnContentChanged(oldContent, newContent);
    }

    public void AttachSandboxHistory(FrameworkElement history)
    {
        _historyHost.Content = history;
        Render();
    }

    public bool GoBack()
    {
        if (GoBackFromThrowingGames()) return true;
        if (IsCollage) { LeaveCollage(); if (!ReturnFromScenario()) Render(); return true; }
        if (IsAnimatedAssetsPreparation)
        {
            BackFromAnimatedAssetsPreparation();
            return true;
        }
        if (IsAnimatedAssets)
        {
            if (_animatedAssets!.Back()) return true;
            if (LeaveAnimatedAssets() && !ReturnFromScenario()) ShowHome();
            return true;
        }
        if (IsNeuroConstructor) { IsNeuroConstructor = false; if (!ReturnFromScenario()) Render(); return true; }
        if (IsCharacterKnowledge)
        {
            if (LeaveCharacterKnowledge() && !ReturnFromScenario()) Render();
            return true;
        }
        if (IsImageLayers) { LeaveImageLayers(); if (!ReturnFromScenario()) Render(); return true; }
        if (IsProfessionalImage || IsProfessionalImagePreparation)
        {
            if (LeaveProfessionalImage() && !ReturnFromScenario()) Render();
            return true;
        }
        if (IsCharacterCards) { if (LeaveCards() && !ReturnFromScenario()) Render(); return true; }
        if (IsVisualScenario) { if (LeaveVisualScenario() && !ReturnFromScenario()) Render(); return true; }
        if (IsGameSounds) { if (LeaveGameSounds() && !ReturnFromScenario()) Render(); return true; }
        if (IsOneC) { if (OneCView?.Checkpoint() == false) return true; IsOneC = false; Render(); return true; }
        if (IsVisualConstructor) { IsVisualConstructor = false; if (!ReturnFromScenario()) Render(); return true; }
        if (IsSpeechAssets) { LeaveSpeechAssets(); Render(); return true; }
        if (IsLivingArcade)
        {
            LivingArcade?.SuspendForNavigation();
            IsLivingArcade = false;
            ShowHome();
            return true;
        }
        if (IsLetItOutChat)
        {
            IsLetItOutChat = false;
            if (!ReturnFromScenario()) Render();
            return true;
        }
        if (IsShorts)
        {
            IsShorts = false;
            if (!ReturnFromScenario()) Render();
            return true;
        }
        if (IsSongClip) { if (SongClip?.LeaveSongClipPage() == false) return true; IsSongClip = false; Render(); return true; }
        if (IsVideoPreparation)
        {
            if (VideoPreparation!.BackStepIfNeeded()) return true;
            if (!VideoPreparation.Checkpoint()) return true;
            IsVideoPreparation = false;
            if (!ReturnFromScenario()) Render();
            return true;
        }
        if (PlaceholderScenarioId is not null)
        {
            PlaceholderScenarioId = null;
            if (!ReturnFromScenario()) Render();
            return true;
        }
        if (ReturnFromScenario()) return true;
        if (IsHome) return false;
        if (IsSandboxLanding) IsSandboxLanding = false;
        else SelectedDirectionId = null;
        Render();
        return true;
    }

    public void ShowHome()
    {
        if (!LeaveCharacterKnowledge() || !LeaveAnimatedAssets()) return;
        if (!LeaveVisualScenario() || !LeaveCards()) return;
        if (!LeaveGameSounds()) return;
        if (!LeaveOneC()) return;
        LeaveSpeechAssets();
        LivingArcade?.SuspendForNavigation();
        IsLivingArcade = false;
        if (SongClip?.LeaveSongClipPage() == false) return;
        IsSongClip = false;
        IsShorts = false;
        if (VideoPreparation?.Checkpoint() == false) return;
        if (!LeaveProfessionalImage()) return;
        IsVisualConstructor = false;
        IsNeuroConstructor = false;
        IsVideoPreparation = false;
        IsLetItOutChat = false;
        LeaveImageLayers();
        LeaveThrowingGames();
        LeaveCollage();
        PlaceholderScenarioId = null;
        _tagReturnDirection = null;
        SelectedDirectionId = null;
        IsSandboxLanding = false;
        Render();
    }

    public void SelectDirection(string id)
    {
        if (!LeaveCharacterKnowledge() || !LeaveAnimatedAssets()) return;
        if (!LeaveVisualScenario() || !LeaveCards()) return;
        if (!LeaveGameSounds()) return;
        if (!LeaveOneC()) return;
        LeaveSpeechAssets();
        LivingArcade?.SuspendForNavigation();
        IsLivingArcade = false;
        if (SongClip?.LeaveSongClipPage() == false) return;
        IsSongClip = false;
        IsShorts = false;
        var node = ScenarioNavigationCatalog.Get(id);
        if (node.Kind != ScenarioNavigationKind.Direction || !node.IsAvailable) return;
        if (VideoPreparation?.Checkpoint() == false) return;
        if (!LeaveProfessionalImage()) return;
        IsVisualConstructor = false;
        IsNeuroConstructor = false;
        IsVideoPreparation = false;
        IsLetItOutChat = false;
        LeaveImageLayers();
        LeaveThrowingGames();
        LeaveCollage();
        PlaceholderScenarioId = null;
        SelectedDirectionId = id;
        IsSandboxLanding = false;
        Render();
    }

    public void OpenScenario(string id) => OpenScenario(id, prepareShorts: true);

    internal void OpenScenario(string id, bool prepareShorts, bool prepareVisual = true,
        Action? openProfessionalImageResult = null)
    {
        // The editor is a separate window. Keep the current page and its drafts intact.
        if (id == ScenarioNavigationCatalog.Character3D)
        {
            var editor = ScenarioNavigationCatalog.Get(id);
            if (editor.IsAvailable) ScenarioRequested?.Invoke(editor.EntryTargetId);
            return;
        }
        if (id == ScenarioNavigationCatalog.ExternalAgents)
        {
            if (Window.GetWindow(this) is { } owner)
                new ExternalAgentConnectionWindow(owner, _localize).ShowDialog();
            return;
        }
        var leavingProfessionalImage = (IsProfessionalImage || IsProfessionalImagePreparation)
            && id != ScenarioNavigationCatalog.ProfessionalImage;
        if (leavingProfessionalImage && IsProfessionalImage && !ProfessionalImageWorkspace!.CanLeave()) return;
        if (!LeaveCharacterKnowledge() || !LeaveAnimatedAssets()) return;
        if (id != ScenarioNavigationCatalog.CharacterCards && !LeaveCards()) return;
        if (id == ScenarioNavigationCatalog.VisualScenario)
        {
            var workspace = OpenVisualWorkspace?.Invoke(prepareVisual);
            if (workspace is null) return;
            VisualWorkspace = workspace;
        }
        else if (!LeaveVisualScenario()) return;
        if (id == ScenarioNavigationCatalog.Shorts && prepareShorts && PrepareShorts?.Invoke() == false) return;
        if (!LeaveGameSounds()) return;
        if (!LeaveOneC()) return;
        if (leavingProfessionalImage)
        {
            if (!LeaveProfessionalImage()) return;
            Render();
        }
        if (id != ScenarioNavigationCatalog.ThrowingGames) LeaveThrowingGames();
        LeaveSpeechAssets();
        if (id != ScenarioNavigationCatalog.Collage) LeaveCollage();
        if (id == ScenarioNavigationCatalog.LivingArcade)
        {
            ScenarioRequested?.Invoke(id);
            return;
        }
        LivingArcade?.SuspendForNavigation();
        IsLivingArcade = false;
        var node = ScenarioNavigationCatalog.Get(id);
        if (node.Kind != ScenarioNavigationKind.Scenario || !node.IsAvailable) return;
        if (id == ScenarioNavigationCatalog.AnimatedAssets)
        {
            ScenarioRequested?.Invoke(id);
            return;
        }
        var group = ScenarioNavigationCatalog.Get(node.ParentId!);
        var leftVisualConstructor = IsVisualConstructor && id != ScenarioNavigationCatalog.VisualConstructor;
        if (leftVisualConstructor) IsVisualConstructor = false;
        SelectedDirectionId = group.ParentId;
        IsNeuroConstructor = id == ScenarioNavigationCatalog.NeuroConstructor;
        PlaceholderScenarioId = null;
        IsSandboxLanding = false;
        IsVideoPreparation = id == ScenarioNavigationCatalog.VideoGeneration;
        IsSongClip = id == ScenarioNavigationCatalog.SongClip;
        IsShorts = id == ScenarioNavigationCatalog.Shorts;
        IsVisualScenario = id == ScenarioNavigationCatalog.VisualScenario;
        if (id == ScenarioNavigationCatalog.CharacterCards)
        {
            if (OpenCards?.Invoke() is not { } workspace) return;
            CardsWorkspace = workspace;
            IsCharacterCards = true;
        }
        IsLetItOutChat = false;
        LeaveImageLayers();
        if (id == ScenarioNavigationCatalog.Collage)
        {
            _collage ??= new Collages.CollageWorkspace(key => _localize(key), CollageAuthor);
            Render();
            return;
        }
        if (IsNeuroConstructor)
        {
            NeuroConstructorPage ??= new NeuroConstructorControl(_localize);
            NeuroConstructorPage.ShowModeChoice();
            Render();
            return;
        }
        if (IsVisualScenario || IsCharacterCards) { Render(); return; }
        if (id == ScenarioNavigationCatalog.LetItOut)
        {
            // The host verifies the existing core before explicitly opening the chat.
            Render();
            ScenarioRequested?.Invoke(node.EntryTargetId);
            return;
        }
        if (IsShorts)
        {
            if (Shorts is null)
            {
                Shorts = new ShortsControl(_localize);
            }
            Render();
            return;
        }
        if (IsSongClip)
        {
            if (SongClip is null)
            {
                SongClip = new SongClipControl(_localize);
                SongClip.HomeRequested += ShowHome;
                SongClip.BackRequested += () => { IsSongClip = false; Render(); };
                SongClipCreated?.Invoke(SongClip);
            }
            Render(); return;
        }
        if (IsVideoPreparation)
        {
            if (VideoPreparation is null)
            {
                VideoPreparation = new VideoPreparationControl(_localize);
                VideoPreparation.HomeRequested += ShowHome;
                VideoPreparationCreated?.Invoke(VideoPreparation);
                VideoPreparation.BackRequested += () =>
                {
                    IsVideoPreparation = false;
                    if (!ReturnFromScenario()) Render();
                };
            }
            Render();
        }
        else if (node.IsPlaceholder)
        {
            PlaceholderScenarioId = id;
            Render();
        }
        else if (id == ScenarioNavigationCatalog.Sandbox)
        {
            IsSandboxLanding = true;
            Render();
        }
        else
        {
            if (leftVisualConstructor) Render();
            if (id == ScenarioNavigationCatalog.ProfessionalImage && openProfessionalImageResult is not null)
                openProfessionalImageResult();
            else
                ScenarioRequested?.Invoke(node.EntryTargetId);
        }
    }

    public void ShowLetItOutChat()
    {
        LivingArcade?.SuspendForNavigation();
        IsLivingArcade = false;
        SelectedDirectionId = ScenarioNavigationCatalog.Experiments;
        PlaceholderScenarioId = null;
        IsSandboxLanding = IsVideoPreparation = IsSongClip = IsShorts = false;
        if (LetItOutChat is null)
        {
            LetItOutChat = new LetItOutChatControl(_localize);
            LetItOutChat.HomeRequested += ShowHome;
            LetItOutChat.BackRequested += () => GoBack();
            LetItOutChatCreated?.Invoke(LetItOutChat);
        }
        IsLetItOutChat = true;
        Render();
    }

    public void NavigateFromTag(ScenarioNavigationTag tag)
    {
        // Use canonical catalog data; the description cannot provide an arbitrary target.
        var target = ScenarioNavigationCatalog.Get(ScenarioNavigationCatalog.GetTag(tag.Id).TargetId);
        if (!target.IsAvailable) return;
        if (target.Id is ScenarioNavigationCatalog.ExternalAgents or ScenarioNavigationCatalog.Character3D)
        {
            OpenScenario(target.Id);
            return;
        }
        var destinationDirection = target.Kind switch
        {
            ScenarioNavigationKind.Direction => target.Id,
            ScenarioNavigationKind.Group => target.ParentId,
            _ => ScenarioNavigationCatalog.Get(target.ParentId!).ParentId
        };
        var returnDirection = _tagReturnDirection;
        if (target.Kind == ScenarioNavigationKind.Scenario || destinationDirection != SelectedDirectionId)
            _tagReturnDirection = SelectedDirectionId;
        switch (target.Kind)
        {
            case ScenarioNavigationKind.Direction: SelectDirection(target.Id); break;
            case ScenarioNavigationKind.Group: SelectDirection(target.ParentId!); break;
            case ScenarioNavigationKind.Scenario:
                OpenScenario(target.Id);
                if (target.Id == ScenarioNavigationCatalog.AnimatedAssets && !IsAnimatedAssets && !IsAnimatedAssetsPreparation) _tagReturnDirection = returnDirection;
                if (target.Id == ScenarioNavigationCatalog.Shorts && !IsShorts
                    || target.Id == ScenarioNavigationCatalog.CharacterCards && !IsCharacterCards
                    || target.Id == ScenarioNavigationCatalog.VisualScenario && !IsVisualScenario) _tagReturnDirection = returnDirection;
                break;
        }
    }

    public bool ReturnFromScenario()
    {
        if (_tagReturnDirection is not { } origin) return false;
        PlaceholderScenarioId = null;
        _tagReturnDirection = null; SelectedDirectionId = origin; IsSandboxLanding = false;
        Render(); return true;
    }

    private void ShowTagDescription(ScenarioNavigationTag tag)
    {
        if (Window.GetWindow(this) is not { } owner) return;
        TagCloud.SuspendForDescription(true);
        try
        {
            var description = new ScenarioTagDescriptionWindow(owner, tag, _localize);
            if (description.ShowDialog() == true) NavigateFromTag(tag);
        }
        finally { TagCloud.SuspendForDescription(false); }
    }

    private bool LeaveCards()
    {
        if (IsCharacterCards && CardsWorkspace?.CanLeave() == false) return false;
        IsCharacterCards = false;
        return true;
    }

    private bool LeaveVisualScenario()
    {
        if (IsVisualScenario && VisualWorkspace?.CanLeave == false) return false;
        IsVisualScenario = false;
        return true;
    }

    internal void ShowImageLayers(ImageLayers.ImageLayersControl workspace)
    {
        _imageLayers = workspace;
        SelectedDirectionId = ScenarioNavigationCatalog.Analysis;
        Content = workspace;
        StateChanged?.Invoke();
    }

    private void LeaveImageLayers()
    {
        if (IsImageLayers) Content = null;
    }

    private void Render()
    {
        if (_collage is { } collage) { Content = collage; StateChanged?.Invoke(); return; }
        if (RenderThrowingGames()) return;
        if (IsAnimatedAssetsPreparation)
        {
            _animationPreparation!.Configure(_localize);
            StateChanged?.Invoke();
            return;
        }
        if (IsAnimatedAssets)
        {
            _animatedAssets!.Configure(_localize);
            StateChanged?.Invoke();
            return;
        }
        if (IsCharacterKnowledge)
        {
            CharacterKnowledgeView!.Configure(_localize);
            Content = CharacterKnowledgeView;
            StateChanged?.Invoke();
            return;
        }
        if (IsProfessionalImagePreparation)
        {
            _professionalImagePreparation!.Configure(_localize);
            StateChanged?.Invoke();
            return;
        }
        if (IsProfessionalImage) { StateChanged?.Invoke(); return; }
        if (IsCharacterCards)
        {
            CardsWorkspace!.RefreshLanguage(_localize);
            Content = CardsWorkspace;
            StateChanged?.Invoke();
            return;
        }
        if (IsVisualScenario) { Content = VisualWorkspace; StateChanged?.Invoke(); return; }
        if (IsGameSounds) { GameSoundsView!.Configure(_localize); Content = GameSoundsView; StateChanged?.Invoke(); return; }
        if (IsOneC) { OneCView!.Configure(_localize); Content = OneCView; StateChanged?.Invoke(); return; }
        if (IsVisualConstructor)
        {
            VisualConstructorView!.Configure(_localize);
            Content = VisualConstructorView;
            StateChanged?.Invoke();
            return;
        }
        if (IsSpeechAssets) { Content = SpeechAssetsView; StateChanged?.Invoke(); return; }
        if (Content == LivingArcade) Content = null;
        if (IsLivingArcade)
        {
            LivingArcade!.Configure(_localize);
            Content = LivingArcade; StateChanged?.Invoke(); return;
        }
        if (Content == LetItOutChat) Content = null;
        if (IsLetItOutChat)
        {
            LetItOutChat!.Configure(_localize);
            Content = LetItOutChat; StateChanged?.Invoke(); return;
        }
        if (Content == Shorts) Content = null;
        if (IsShorts) { Content = Shorts; StateChanged?.Invoke(); return; }
        if (Content == SongClip) Content = null;
        if (IsSongClip) { Content = SongClip; StateChanged?.Invoke(); return; }
        if (Content == VideoPreparation) Content = null;
        if (IsVideoPreparation)
        {
            VideoPreparation!.Configure(_localize);
            Content = VideoPreparation; StateChanged?.Invoke(); return;
        }
        if (IsImageLayers) { StateChanged?.Invoke(); return; }
        if (IsNeuroConstructor && NeuroConstructorPage is { } neuro)
        {
            neuro.Configure(_localize);
            Content = neuro;
            StateChanged?.Invoke();
            return;
        }
        if (_historyHost.Parent is System.Windows.Controls.Panel previous) previous.Children.Remove(_historyHost);
        if (TagCloud.Parent is System.Windows.Controls.Panel previousCloud) previousCloud.Children.Remove(TagCloud);
        _directionBody = null; _scenarioScroll = null;
        _tiles = null;
        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition());
        var heading = new StackPanel { Margin = new Thickness(8, 0, 8, 22) };
        var placeholder = PlaceholderScenarioId is { } placeholderId ? ScenarioNavigationCatalog.Get(placeholderId) : null;
        if (!IsHome)
        {
            var crumb = Text(_localize("WorkStart.Title") + "  ›  " +
                _localize(ScenarioNavigationCatalog.Get(SelectedDirectionId!).TitleKey) +
                (placeholder is null ? "" : "  ›  " + _localize(ScenarioNavigationCatalog.Get(placeholder.ParentId!).TitleKey)), "UiSmallFontSize", secondary: true);
            heading.Children.Add(crumb);
        }
        var titleKey = placeholder?.TitleKey ?? (IsHome ? "WorkStart.Title" : IsSandboxLanding
            ? "WorkStart.ReasoningTitle" : ScenarioNavigationCatalog.Get(SelectedDirectionId!).TitleKey);
        var hintKey = placeholder?.DescriptionKey ?? (IsHome ? "Navigation.HomeHint" : IsSandboxLanding
            ? "Navigation.SandboxHint" : ScenarioNavigationCatalog.Get(SelectedDirectionId!).DescriptionKey);
        heading.Children.Add(Text(_localize(titleKey), "UiPageTitleFontSize", title: true));
        heading.Children.Add(Text(_localize(hintKey), "UiBodyFontSize", secondary: true));
        root.Children.Add(heading);
        var body = new StackPanel();
        if (IsHome)
        {
            _tiles = new UniformGrid { Columns = 2 };
            foreach (var node in ScenarioNavigationCatalog.Children(null))
                _tiles.Children.Add(Card(node, () => SelectDirection(node.Id), direction: true));
            body.Children.Add(_tiles);
            var shortcuts = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
            shortcuts.Children.Add(CreateArcadeEntrance());
            shortcuts.Children.Add(CreateAnimatedAssetsEntrance());
            shortcuts.Children.Add(CreateHomeShortcut("external-agents", "ExternalAgents.Title", "ExternalAgents.Open", ScenarioNavigationCatalog.ExternalAgents));
            body.Children.Add(shortcuts);
        }
        else if (placeholder is not null)
        {
            AutomationProperties.SetAutomationId(body, "Navigation.Placeholder");
            body.Children.Add(Text(_localize("Navigation.Placeholder"), "UiBodyFontSize", secondary: true));
        }
        else if (IsSandboxLanding)
        {
            var start = LiteraryUi.Button(_localize("Navigation.SandboxNew"),
                () => ScenarioRequested?.Invoke(ScenarioNavigationCatalog.Sandbox), primary: true);
            start.Margin = new Thickness(8, 0, 8, 16);
            start.HorizontalAlignment = System.Windows.HorizontalAlignment.Left;
            AutomationProperties.SetAutomationId(start, "Navigation.SandboxNew");
            body.Children.Add(start);
            _historyHost.Margin = new Thickness(8, 0, 8, 8);
            body.Children.Add(_historyHost);
        }
        else
        {
            RenderDirectionCards(body, SelectedDirectionId!);
        }
        var scroll = new ScrollViewer
        {
            Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            PanningMode = PanningMode.VerticalOnly
        };
        Grid.SetRow(scroll, 1);
        if (!IsHome && !IsSandboxLanding && placeholder is null)
        {
            Grid.SetRow(scroll, 0);
            _scenarioScroll = scroll;
            _directionBody = new Grid();
            _directionBody.Children.Add(scroll); _directionBody.Children.Add(TagCloud);
            Grid.SetRow(_directionBody, 1); root.Children.Add(_directionBody);
        }
        else root.Children.Add(scroll);
        Content = root;
        UpdateColumns();
        StateChanged?.Invoke();
    }

    private Button Card(ScenarioNavigationNode node, Action action, bool direction)
    {
        var button = new Button
        {
            Tag = node.Id, IsEnabled = node.IsAvailable,
            HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch
        };
        button.SetResourceReference(StyleProperty, direction ? "NavigationTileStyle" : "NavigationScenarioStyle");
        AutomationProperties.SetAutomationId(button, "Navigation." + node.Id);
        AutomationProperties.SetName(button, _localize(node.TitleKey));
        AutomationProperties.SetHelpText(button, _localize(node.DescriptionKey));
        var content = new StackPanel();
        var icon = ScenarioNavigationIcon.Create(node.Icon);
        icon.Margin = new Thickness(0, 0, 0, 16);
        content.Children.Add(icon);
        content.Children.Add(Text(_localize(node.TitleKey), "UiCardTitleFontSize", title: true));
        content.Children.Add(Text(_localize(node.DescriptionKey), "UiBodyFontSize", secondary: true));
        if (!node.IsAvailable)
        {
            content.Children.Add(Text(_localize("Navigation.Soon"), "UiSmallFontSize", title: true));
            ToolTipService.SetShowOnDisabled(button, true);
            button.ToolTip = _localize("Navigation.Soon");
        }
        if (direction) button.Content = content;
        else
        {
            var compact = new Grid();
            compact.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compact.ColumnDefinitions.Add(new ColumnDefinition());
            icon.Width = icon.Height = 28; icon.Margin = new Thickness(0, 4, 14, 0);
            content.Children.Remove(icon); compact.Children.Add(icon);
            var labels = new StackPanel();
            labels.Children.Add(Text(_localize(node.TitleKey), "UiSectionFontSize", title: true));
            labels.Children.Add(Text(_localize(node.DescriptionKey), "UiSmallFontSize", secondary: true));
            Grid.SetColumn(labels, 1); compact.Children.Add(labels); button.Content = compact;
        }
        button.Click += (_, _) => action();
        return button;
    }

    private static TextBlock Text(string text, string sizeKey, bool title = false, bool secondary = false)
    {
        var block = new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4),
            FontWeight = title ? FontWeights.SemiBold : FontWeights.Normal
        };
        block.SetResourceReference(TextBlock.FontSizeProperty, sizeKey);
        block.SetResourceReference(TextBlock.ForegroundProperty, secondary ? "TextSecondaryBrush" : "TextPrimaryBrush");
        return block;
    }

    public void UpdateResponsiveLayout() => UpdateColumns();

    private void UpdateColumns()
    {
        var font = TryFindResource("UiBodyFontSize") is double size ? size : 14;
        if (_tiles is not null) _tiles.Columns = ActualWidth > 0 && ActualWidth < 680 * font / 14 ? 1 : 2;
        if (_directionBody is not null && _scenarioScroll is not null)
        {
            var narrow = ActualWidth > 0 && ActualWidth < 850 * font / 14;
            var columns = narrow ? 1 : 2;
            if (_directionBody.ColumnDefinitions.Count != columns)
            {
                _directionBody.ColumnDefinitions.Clear(); _directionBody.RowDefinitions.Clear();
                for (var i = 0; i < columns; i++) _directionBody.ColumnDefinitions.Add(new ColumnDefinition());
                for (var i = 0; i < (narrow ? 2 : 1); i++) _directionBody.RowDefinitions.Add(new RowDefinition());
                Grid.SetColumnSpan(TagCloud, narrow ? 1 : 2);
                Grid.SetRow(TagCloud, narrow ? 1 : 0);
                System.Windows.Controls.Panel.SetZIndex(TagCloud, narrow ? 0 : -1);
                if (!narrow) _scenarioScroll.Background = System.Windows.Media.Brushes.Transparent;
                else _scenarioScroll.ClearValue(ScrollViewer.BackgroundProperty);
                TagCloud.Planet.PlaceBesideCards(!narrow);
            }
            TagCloud.RefreshPositions();
        }
    }
}
