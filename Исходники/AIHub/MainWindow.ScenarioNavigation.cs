using System.Windows;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.ThrowingGames;

namespace AIHub;

public partial class MainWindow
{
    private void InitializeScenarioNavigation()
    {
        ScenarioNavigationPage.ConfigureFavorites(ScenarioFavoritesStore.ForCurrentUser());
        ScenarioNavigationPage.FavoritesSaveCompleted += saved =>
        {
            var message = L("Navigation.FavoritesSaveError");
            if (!saved) StatusText.Text = message;
            else if (StatusText.Text == message) RefreshScenarioNavigationState();
        };
        WorkStartPage.Children.Remove(PreviousWorkExpander);
        ScenarioNavigationPage.AttachSandboxHistory(PreviousWorkExpander);
        ScenarioNavigationPage.StateChanged += RefreshScenarioNavigationState;
        ScenarioNavigationPage.StateChanged += RefreshLivingArcadeHeader;
        ScenarioNavigationPage.IsVisibleChanged += (_, _) =>
        {
            RefreshWorkStartWorkspaceLayout();
            RefreshProfessionalImageModelControls();
            RefreshProfessionalPromptInput();
        };
        ScenarioNavigationPage.VideoPreparationCreated += ConfigureVideoConcept;
        ScenarioNavigationPage.SongClipCreated += ConfigureSongClip;
        ScenarioNavigationPage.OpenCards = ConfigureCharacterCards;
        ScenarioNavigationPage.OpenVisualWorkspace = ConfigureVisualScenario;
        ScenarioNavigationPage.CollageAuthor = () => _userProfile.DisplayName;
        ScenarioNavigationPage.LetItOutChatCreated += ConfigureLetItOutChat;
        ScenarioNavigationPage.ScenarioRequested += async id =>
        {
            if (id == ScenarioNavigationCatalog.Character3D)
            {
                OpenCharacter3D();
                return;
            }
            PrepareScenarioNavigation(id);
            switch (id)
            {
                case ScenarioNavigationCatalog.GameSounds:
                    await ScenarioNavigationPage.OpenGameSoundsAsync(this, () => _localizationService.CurrentLanguageCode);
                    break;
                case ScenarioNavigationCatalog.ThrowingGames:
                    ScenarioNavigationPage.ShowThrowingGamesPreparation(
                        () => BackToStartButton_Click(this, new RoutedEventArgs()),
                        () => _userProfile.DisplayName,
                        createExpansion: CreateThrowingGameExpansion,
                        createRefinementComponents: ProfessionalImageComponents,
                        requirements: ThrowingGamePreparation.Items(_storageSettings,
                            _appSettings.ModelDownloads.MaximumParallelConnections,
                            new DelegateModelUsageGuard(id => _managedModelOperationActive
                                || _backgroundOperations?.IsRunning == true || IsManagedModelActive(id)),
                            CreateThrowingGameExpansion));
                    break;
                case ScenarioNavigationCatalog.OneC:
                    ScenarioNavigationPage.ShowOneC(this);
                    break;
                case ScenarioNavigationCatalog.VisualConstructor:
                    ScenarioNavigationPage.ShowVisualConstructor();
                    break;
                case ScenarioNavigationCatalog.VideoRepair:
                    await OpenVideoRepairAsync();
                    break;
                case ScenarioNavigationCatalog.SoundWorkshop:
                    OpenSoundWorkshop();
                    break;
                case ScenarioNavigationCatalog.SpeechAssets:
                    ScenarioNavigationPage.ShowSpeechAssets(this);
                    break;
                case ScenarioNavigationCatalog.AnimatedAssets:
                    OpenAnimatedAssets();
                    break;
                case ScenarioNavigationCatalog.LivingArcade:
                    await OpenLivingArcadeAsync();
                    break;
                case ScenarioNavigationCatalog.LetItOut:
                    await OpenLetItOutAsync();
                    break;
                case ScenarioNavigationCatalog.Dictation:
                    DockDictation();
                    break;
                case ScenarioNavigationCatalog.BookConversion:
                    OpenBookConversionUtility();
                    break;
                case ScenarioNavigationCatalog.OfficeReader:
                    OpenOfficeReader();
                    break;
                case ScenarioNavigationCatalog.OfficeEditor:
                    OpenOfficeEditor();
                    break;
                case ScenarioNavigationCatalog.LyricVideo:
                    OpenLyricVideoUtility();
                    break;
                case ScenarioNavigationCatalog.PhotoNarrator:
                    OpenPhotoNarrator();
                    break;
                case ScenarioNavigationCatalog.VideoEditor:
                    OpenVideoEditorUtility();
                    break;
                case ScenarioNavigationCatalog.VideoUpscale:
                    OpenUpscaleUtility();
                    break;
                case ScenarioNavigationCatalog.VideoConverter:
                    OpenVideoConverter();
                    break;
                case ScenarioNavigationCatalog.MaterialLinks:
                    OpenMaterialLinks();
                    break;
                case ScenarioNavigationCatalog.Metadata:
                    OpenMetadataUtility();
                    break;
                case ScenarioNavigationCatalog.MusicLoraTraining:
                    OpenMusicLoraTrainingUtility();
                    break;
                case ScenarioNavigationCatalog.RagBooks:
                    OpenRagBooksScenario();
                    break;
                case ScenarioNavigationCatalog.CharacterKnowledge:
                    ScenarioNavigationPage.ShowCharacterKnowledge(this, () => _localizationService.CurrentLanguageCode);
                    break;
                case ScenarioNavigationCatalog.CharacterLibrary:
                    OpenCharacterLibrary();
                    break;
                case ScenarioNavigationCatalog.Publisher:
                    OpenPublisherScenario();
                    break;
                case ScenarioNavigationCatalog.Music:
                    OpenMusicScenario();
                    break;
                case ScenarioNavigationCatalog.ImageUtility:
                    OpenImageUtilityScenario();
                    break;
                case ScenarioNavigationCatalog.VectorGeneration:
                    OpenVectorGenerationScenario();
                    break;
                case ScenarioNavigationCatalog.VectorEditor:
                    OpenVectorEditorScenario();
                    break;
                case ScenarioNavigationCatalog.ImageGeneration:
                    OpenImageGenerationScenario();
                    break;
                case ScenarioNavigationCatalog.ProfessionalImage:
                    OpenProfessionalImagePreparation();
                    break;
                case ScenarioNavigationCatalog.Island:
                    OpenIslandEditor();
                    break;
                case ScenarioNavigationCatalog.MailHub:
                    OpenMailHub();
                    break;
                case ScenarioNavigationCatalog.Capture:
                    OpenCaptureScenario();
                    break;
                case ScenarioNavigationCatalog.Finance:
                    OpenFinancialScenario();
                    break;
                case ScenarioNavigationCatalog.Literary:
                    SelectLiteraryScenarioButton_Click(this, new RoutedEventArgs());
                    break;
                case ScenarioNavigationCatalog.Images:
                    SelectImageAnalysisButton_Click(this, new RoutedEventArgs());
                    break;
                case ScenarioNavigationCatalog.ImageLayers:
                    await OpenImageLayersAsync();
                    break;
                case ScenarioNavigationCatalog.Sandbox:
                    SelectReasoningModeButton_Click(this, new RoutedEventArgs());
                    break;
            }
        };
    }

    private ThrowingGameExpansion CreateThrowingGameExpansion() => new(ProfessionalImageComponents());

    private void PrepareScenarioNavigation(string id)
    {
        if (id == ScenarioNavigationCatalog.Character3D) return;
        if (id != ScenarioNavigationCatalog.VideoRepair && _videoRepair is { Busy: false }) CloseVideoRepair();
        CloseSoundWorkshop(false);
        CapturePage.Visibility = Visibility.Collapsed;
        GenerationPage.Visibility = Visibility.Collapsed;
        VectorPage.Visibility = Visibility.Collapsed;
        ImageUtilityPage.Visibility = Visibility.Collapsed;
        MusicPage.Visibility = Visibility.Collapsed;
        RagBooksPageHost.Visibility = Visibility.Collapsed;
        if (id != ScenarioNavigationCatalog.Finance)
        {
            FinancialPage.Visibility = Visibility.Collapsed;
            ScenarioNavigationPage.Visibility = Visibility.Visible;
        }
    }

    private void RefreshScenarioNavigationState()
    {
        RefreshWorkStartWorkspaceLayout();
        RefreshProfessionalImageModelControls();
        RefreshProfessionalPromptInput();
        if (WorkStartPage.Visibility != Visibility.Visible) return;
        if (_soundWorkshop != null || _videoRepair != null) { BackFromWorkStartButton.Visibility = Visibility.Collapsed; StatusText.Text = ""; return; }
        if (ScenarioNavigationPage.IsShorts && ScenarioNavigationPage.Shorts is { } shorts) ConfigureShorts(shorts);
        BackFromWorkStartButton.Visibility = ScenarioNavigationPage.IsVideoPreparation || ScenarioNavigationPage.IsSongClip
            || ScenarioNavigationPage.IsLetItOutChat || ScenarioNavigationPage.IsLivingArcade || ScenarioNavigationPage.IsVisualConstructor
            || ScenarioNavigationPage.IsProfessionalImage || ScenarioNavigationPage.HasThrowingGamesNavigation
            ? Visibility.Collapsed : Visibility.Visible;
        if (ScenarioNavigationPage.IsAnimatedAssets || ScenarioNavigationPage.IsAnimatedAssetsPreparation
            || ScenarioNavigationPage.IsImageLayers || ScenarioNavigationPage.IsProfessionalImage || ScenarioNavigationPage.IsProfessionalImagePreparation
            || ScenarioNavigationPage.IsCharacterKnowledge || ScenarioNavigationPage.IsNeuroConstructor || ScenarioNavigationPage.IsCollage
            || ScenarioNavigationPage.IsVisualConstructor || ScenarioNavigationPage.IsThrowingGames)
        { StatusText.Text = ""; return; }
        if (ScenarioNavigationPage.IsCharacterCards || ScenarioNavigationPage.IsVisualScenario || ScenarioNavigationPage.IsShorts || ScenarioNavigationPage.IsVideoPreparation || ScenarioNavigationPage.IsSongClip || ScenarioNavigationPage.IsLetItOutChat || ScenarioNavigationPage.IsLivingArcade) { StatusText.Text = ""; return; }
        if (ScenarioNavigationPage.PlaceholderScenarioId is not null) { StatusText.Text = L("Navigation.Soon"); return; }
        if (RagBooksPageHost.Visibility == Visibility.Visible) { StatusText.Text = ""; return; }
        if (VectorPage.Visibility == Visibility.Visible || MusicPage.Visibility == Visibility.Visible || FinancialPage.Visibility == Visibility.Visible || CapturePage.Visibility == Visibility.Visible || GenerationPage.Visibility == Visibility.Visible || ImageUtilityPage.Visibility == Visibility.Visible) { StatusText.Text = ""; return; }
        if (ScenarioNavigationPage.IsSandboxLanding) RefreshPreviousSessions(onlyIfIdle: true);
        StatusText.Text = L(ScenarioNavigationPage.IsSandboxLanding
            ? "Navigation.SandboxStatus" : "Status.WorkStartOpened");
    }

    private void RefreshProfessionalImageModelControls()
    {
        var controls = ScenarioNavigationPage.IsVisible && ScenarioNavigationPage.IsProfessionalImage
            ? ScenarioNavigationPage.ProfessionalImageWorkspace?.ModelControls : null;
        ProfessionalImageModelControlsHost.Content = controls;
        ProfessionalImageModelControlsHost.Visibility = controls is null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal bool ShowNeuroConstructorResult(string projectId, string? runId = null)
    {
        ShowBackgroundScenarioPage(WorkStartPage);
        PrepareScenarioNavigation(ScenarioNavigationCatalog.NeuroConstructor);
        ScenarioNavigationPage.OpenScenario(ScenarioNavigationCatalog.NeuroConstructor);
        return ScenarioNavigationPage.IsNeuroConstructor
            && ScenarioNavigationPage.NeuroConstructorPage?.ShowResult(projectId, runId) == true;
    }
}
