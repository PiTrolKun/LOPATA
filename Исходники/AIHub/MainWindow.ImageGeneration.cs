using System.Windows;
using AIHub.Services;
using AIHub.Controls;

namespace AIHub;

public partial class MainWindow
{
    private readonly ImageGenerationSettingsControl _generationSettings = new();
    private ImagePromptAssistant? _imagePromptAssistant;
    private void ConfigureImageGeneration() => ConfigureImageGeneration(GenerationPage);
    private void ConfigureImageGeneration(ImageGenerationControl page)
    {
        ConfigureGenerationReferences(page);
        _imagePromptAssistant ??= new(_userContextService);
        page.ConfigurePromptAssistant(_imagePromptAssistant, () =>
        {
            var check = _coreModelManager.Check(_storageSettings);
            return check.Availability == AIHub.Models.CoreModelAvailability.Installed ? check.ModelPath : null;
        });
        page.ConfigureOutput(_appSettings.ImageGeneration, () => { _appSettingsStore.Save(_appSettings); RefreshGenerationSettings(); });
        page.ConfigureMetadata(() => _userProfile.DisplayName);
        page.Configure(L, _storageSettings, _appSettings.ModelDownloads?.MaximumParallelConnections ?? 0, _localizationService.CurrentLanguageCode);
    }
    private void RefreshGenerationSettings()
    { _generationSettings.Configure(_appSettings.ImageGeneration, L); RefreshGenerationHeader(); }
    private void RefreshGenerationHeader()
    {
        var visible = GenerationPage.IsVisible && GenerationPage.IsChat;
        var music = MusicPage.IsVisible && MusicPage.IsWorkspace;
        var vector = VectorPage.IsVisible && VectorPage.IsChat;
        GenerationModelButton.Visibility = visible || music ? Visibility.Visible : Visibility.Collapsed;
        GenerationClearButton.Visibility = visible || vector ? Visibility.Visible : Visibility.Collapsed;
        GenerationClearButton.IsEnabled = vector ? VectorPage.CanClearWorkspace : GenerationPage.CanChangeModel;
        GenerationModelButton.IsEnabled = music ? MusicPage.CanChangeModel : GenerationPage.CanChangeModel;
        var changeModel = L(music ? "Music.Models.ChangeModel" : "Generation.ChangeModel");
        GenerationModelButton.ToolTip = changeModel; GenerationClearButton.ToolTip = L("Generation.ClearWorkspace");
        GenerationModelButton.Content = L("Generation.ModelSymbol");
        System.Windows.Automation.AutomationProperties.SetName(GenerationModelButton, changeModel);
        System.Windows.Automation.AutomationProperties.SetName(GenerationClearButton, L("Generation.ClearWorkspace"));
        GenerationModelButton.SetResourceReference(System.Windows.Controls.Control.ForegroundProperty, "TextPrimaryBrush");
    }
    private void GenerationModelButton_Click(object sender, RoutedEventArgs e) {
        if (MusicPage.IsVisible && MusicPage.IsWorkspace) MusicPage.ShowModelMenu(GenerationModelButton);
        else GenerationPage.ShowModelMenu(GenerationModelButton);
    }
    private void GenerationClearButton_Click(object sender, RoutedEventArgs e)
    { if (VectorPage.IsVisible) VectorPage.ClearWorkspace(); else GenerationPage.ClearWorkspace(); }
    private void OpenImageGenerationScenario()
    {
        VectorPage.Visibility = Visibility.Collapsed;
        ImageUtilityPage.Visibility = Visibility.Collapsed;
        ConfigureImageGeneration();
        if (ScenarioNavigationPage.IsHome) ScenarioNavigationPage.SelectDirection(ScenarioNavigationCatalog.Creation);
        ScenarioNavigationPage.Visibility = Visibility.Collapsed;
        FinancialPage.Visibility = Visibility.Collapsed; CapturePage.Visibility = Visibility.Collapsed;
        GenerationPage.Visibility = Visibility.Visible; StatusText.Text = "";
    }
    private void RegisterImageGenerationBackgroundOperation()
    {
        GenerationPage.ShapePoseRequested = PickCharacter3DPose;
        GenerationPage.EnableModelWarmup();
        GenerationPage.CanRemoveModel = CanRemoveImageGenerationModel;
        GenerationPage.RemoveModelRequested = RemoveImageGenerationModelAsync;
        GenerationPage.WorkspaceChanged += RefreshGenerationHeader;
        GenerationPage.IsVisibleChanged += (_, _) => RefreshGenerationHeader();
        ConfigureImageGeneration(); RefreshGenerationSettings();
        _backgroundOperations!.Register(ImageGenerationCatalog.BackgroundKind, async (state, token) =>
        { ConfigureImageGeneration(); await GenerationPage.ResumeAsync(state, token); });
        _backgroundOperations.Register(ImageGenerationControl.WarmupKind, async (state, token) =>
        { ConfigureImageGeneration(); await GenerationPage.ResumeWarmupAsync(state, token); });
        _backgroundOperations.Register(ImagePromptAssistant.BackgroundKind, async (state, token) =>
        { ConfigureImageGeneration(); await GenerationPage.ResumePromptAsync(state, token); });
        _backgroundOperations.Register(ImageReferenceAnalyzer.BackgroundKind, async (state, token) =>
        { ConfigureImageGeneration(); await GenerationPage.ResumeReferenceAsync(state, token); });
        _backgroundOperations.Changed += () => Dispatcher.BeginInvoke(GenerationPage.RefreshBackgroundStatus);
        Closed += (_, _) => { GenerationPage.DisposeRuntime(); _imagePromptAssistant?.Dispose(); _imageReferenceAnalyzer?.Dispose(); };
    }
}
