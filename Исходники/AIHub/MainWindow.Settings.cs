using System.Windows;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using ComboBox = System.Windows.Controls.ComboBox;

namespace AIHub;

public partial class MainWindow
{
    private SettingsCardFactory? _settingsCards;
    private readonly ComboBox _closeBehavior = new() { MaxWidth = 440, HorizontalAlignment = System.Windows.HorizontalAlignment.Stretch, Margin = new(0, 0, 0, 12) };
    private System.Windows.Controls.Button? _settingsThemeButton;
    private ModelStorageRelocationControl? _modelStorageRelocation;
    private bool _refreshingSettingsWorkspace;
    private System.Windows.Controls.CheckBox? _autostartSwitch, _autoResumeSwitch;

    private void InitializeSettingsWorkspace()
    {
        _settingsCards = new(L);
        SettingsNavigator.Configure(L, section =>
        {
            if (_appSettings.Behavior.LastSettingsSection == section) return;
            _appSettings.Behavior.LastSettingsSection = section; _appSettingsStore.Save(_appSettings);
        }, OpenApplicationUpdates);
        // Reparent each existing named card exactly once. Its values and event handlers remain intact.
        ((System.Windows.Controls.Panel)OpenImagesFolderButton.Parent).Children.Remove(OpenImagesFolderButton);
        ((System.Windows.Controls.Panel)ComponentLicensesButton.Parent).Children.Remove(ComponentLicensesButton);
        _closeBehavior.SelectionChanged += (_, _) =>
        {
            if (_refreshingSettingsWorkspace || _closeBehavior.SelectedIndex < 0) return;
            _appSettings.Behavior.AskBeforeClosing = _closeBehavior.SelectedIndex == 0;
            if (_closeBehavior.SelectedIndex > 0) _appSettings.Behavior.CloseToTray = _closeBehavior.SelectedIndex == 2;
            _appSettingsStore.Save(_appSettings);
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(_closeBehavior, "Settings.CloseBehavior");
        var general = _settingsCards.Card(_settingsCards.Label("Settings.Behavior.Close", true), _closeBehavior,
            _settingsCards.Label("Settings.Behavior.CloseHelp"));
        _autostartSwitch = _settingsCards.Switch("Settings.Behavior.Autostart", "Settings.Autostart", SetAutostart);
        _autoResumeSwitch = _settingsCards.Switch("Settings.Behavior.AutoResume", "Settings.AutoResume", enabled =>
        {
            if (_refreshingSettingsWorkspace) return;
            _appSettings.Behavior.AutoResumeBackgroundOperation = enabled; _appSettingsStore.Save(_appSettings);
            RefreshBackgroundResumeSchedule();
        });
        var startup = _settingsCards.Card(_autostartSwitch, _settingsCards.Label("Settings.Behavior.AutostartHelp"),
            _autoResumeSwitch, _settingsCards.Label("Settings.Behavior.AutoResumeHelp"));
        _imageShellIntegrationSwitch = _settingsCards.Switch("WindowsIntegration.Enabled", "Settings.ImageShellIntegration", SetImageShellIntegration);
        _bookShellIntegrationSwitch = _settingsCards.Switch("WindowsIntegration.BooksEnabled", "Settings.BookShellIntegration", SetBookShellIntegration);
        _vectorEditorSwitch = _settingsCards.Switch("Vector.Editor.Enabled", "Settings.VectorEditorEnabled", SetVectorEditorEnabled);
        _readerShellSwitch = _settingsCards.Switch("Reader.Windows.Enabled", "Settings.ReaderIntegration", SetReaderIntegration);
        _collectionSwitch = _settingsCards.Switch("Collection.Enabled", "Settings.CollectionIntegration", SetCollectionIntegration);
        _collectionOpen = _settingsCards.Action("Settings.CollectionOpen", "Collection.Open", OpenCollection);
        var windowsIntegration = _settingsCards.Card(_settingsCards.Label("WindowsIntegration.Title", true),
            _imageShellIntegrationSwitch, _settingsCards.Label("WindowsIntegration.Help"),
            _bookShellIntegrationSwitch, _settingsCards.Label("WindowsIntegration.BooksHelp"),
            _vectorEditorSwitch, _settingsCards.Label("Vector.Editor.EnabledHelp"),
            _readerShellSwitch, _settingsCards.Label("Reader.Windows.Help"),
            _settingsCards.Action("Settings.ReaderFormats", "Reader.Windows.Formats", (_, _) => OpenReaderWindowsSettings()),
            _collectionSwitch, _settingsCards.Label("Collection.Help"), _collectionOpen,
            _settingsCards.Action("Settings.CollectionFolders", "Collection.Folders", ChooseCollectionFolders));
        var folders = _settingsCards.Card(_settingsCards.Label("Settings.Navigation.Folders", true), OpenImagesFolderButton);
        _generationSettings.Configure(_appSettings.ImageGeneration, L);
        _generationSettings.Changed += () => _appSettingsStore.Save(_appSettings);
        var generationFolder = _settingsCards.Card(_settingsCards.Label("Generation.Title", true), _generationSettings);
        _settingsThemeButton = _settingsCards.Action("Settings.Theme", "Settings.Navigation.Theme", ThemeToggleButton_Click);
        var theme = _settingsCards.Card(_settingsCards.Label("Settings.Navigation.Theme", true), _settingsThemeButton);
        var captureTitle = _settingsCards.Label("Capture.Title", true);
        captureTitle.Margin = new(0);
        var utilities = new Expander
        {
            Header = captureTitle, Content = _captureSettings, IsExpanded = false,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch, Margin = new(0, 0, 0, 14)
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(utilities, "Capture.Settings.Expander");
        var aboutButton = _settingsCards.Action("Settings.About", "About.Title", AboutButton_Click);
        var about = _settingsCards.Card(new TextBlock { Text = Title, FontWeight = FontWeights.SemiBold }, aboutButton);
        InitializeEngineSetSettings();
        var engines = _settingsCards.Card(_settingsCards.Label("EngineSets.Title", true),
            _settingsCards.Label("EngineSets.Help"), _engineSets);
        if (SettingsLanguageCard.Child is StackPanel translations)
            translations.Children.Add(_settingsCards.Action("Settings.LanguageImport", "VoiceNotifications.Import", (_, _) => _ = ImportVoiceNotificationPackageAsync()));

        void Section(string id, string icon, params FrameworkElement[] cards) => SettingsNavigator.AddSection(id, icon,
            "Settings.Navigation." + id + ".Title", "Settings.Navigation." + id + ".Help", cards);
        Section("general", "\uE713", general, startup, windowsIntegration, folders, generationFolder);
        Section("interface", "\uE771", theme, SettingsLanguageCard, SettingsInterfaceCard);
        Section("voice", "\uE767", CreateVoiceNotificationSettings(), SettingsVoiceCard, _settingsCards.Card(_dictationSettings));
        Section("models", "\uE8F1", SettingsAutonomyCard, ManagedModelsExpander);
        Section("components", "\uE74C", ProcessingComponentsExpander, ViewerComponentsExpander, _settingsCards.Card(ComponentLicensesButton));
        Section("engines", "\uE713", engines);
        _modelStorageRelocation = new(L, () => _storageSettings, () =>
        {
            _storageSettingsStore.Save(_storageSettings);
            RefreshStorageLists();
            UpdateStorageSteps();
        }, () => _managedModelOperationActive, _backgroundLifetime.Token);
        _modelStorageRelocation.AddressesChanged += () =>
        {
            if (!_managedModelsInitialized) return;
            _managedModelLibrary = new ManagedModelLibraryStore().LoadAll();
            ApplyManagedModelFilter();
        };
        var storageCard = _settingsCards.Card(_modelStorageRelocation,
            _settingsCards.Action("Settings.ResultFolders", "FirstLaunch.Folders.Title", (_, _) => OpenFirstLaunchWizard(fromSettings: true)));
        Section("downloads", "\uE896", SettingsDownloadsCard, storageCard);
        Section("utilities", "\uE90F", utilities);
        Section("island", "\uE7F4", _settingsCards.Card(_islandSettingsHost));
        var networkSetup = _settingsCards.Action("Settings.NetworkMonitor", "Resources.NetworkSetup", InstallNetworkMonitor);
        var networkCard = _settingsCards.Card(_settingsCards.Label("Resources.Network", true),
            _settingsCards.Label("Resources.NetworkSetupHelp"), networkSetup);
        networkCard.Visibility = NetworkMonitorSetup.IsPackaged ? Visibility.Visible : Visibility.Collapsed;
        var checks = _settingsCards.Action("Settings.StandChecks", "Stand.Title", (_, _) => OpenStandChecks());
        var checkCard = _settingsCards.Card(_settingsCards.Label("Stand.Intro"), checks);
        var reports = CreateReportSettings();
        var reportCard = _settingsCards.Card(reports);
        Section("diagnostics", "\uE9D9", reportCard, checkCard, CreateInspectorSettings(_settingsCards), SettingsDiagnosticsCard, networkCard);
        Section("about", "\uE946", about);

        void Target(string id, string section, string title, string help, FrameworkElement? element = null) =>
            SettingsNavigator.AddTarget(new(id, section, title, help, "Settings.Keywords." + section), element);
        Target("updates", "updates", "Updates.Title", "Settings.Navigation.UpdatesHelp");
        if (NetworkMonitorSetup.IsPackaged)
            Target("network-monitor", "diagnostics", "Resources.NetworkSetup", "Resources.NetworkSetupHelp", networkSetup);
        Target("island", "island", "Island.Title", "Island.Description", _islandSettingsHost);
        Target("close", "general", "Settings.Behavior.Close", "Settings.Behavior.CloseHelp", _closeBehavior);
        Target("autostart", "general", "Settings.Behavior.Autostart", "Settings.Behavior.AutostartHelp", _autostartSwitch);
        Target("autoresume", "general", "Settings.Behavior.AutoResume", "Settings.Behavior.AutoResumeHelp", _autoResumeSwitch);
        Target("windows-integration", "general", "WindowsIntegration.Title", "WindowsIntegration.Help", _imageShellIntegrationSwitch);
        Target("book-windows-integration", "general", "WindowsIntegration.BooksEnabled", "WindowsIntegration.BooksHelp", _bookShellIntegrationSwitch);
        Target("reader-windows-integration", "general", "Reader.Windows.Formats", "Reader.Windows.Help", _readerShellSwitch);
        Target("collection-windows-integration", "general", "Collection.Title", "Collection.Help", _collectionSwitch);
        Target("svg-editor", "general", "Vector.Editor.Enabled", "Vector.Editor.EnabledHelp", _vectorEditorSwitch);
        Target("folders", "general", "ImageInput.Folder", "Settings.Navigation.Folders", OpenImagesFolderButton);
        Target("generation-folder", "general", "Generation.OutputFolder", "Generation.ChooseFolder", _generationSettings);
        Target("theme", "interface", "Settings.Navigation.Theme", "Settings.Navigation.interface.Help", _settingsThemeButton);
        Target("language", "interface", "Settings.LanguageTitle", "Settings.LanguageHelp", LanguageComboBox);
        Target("translations", "interface", "Settings.Navigation.Translations", "Settings.LanguageHelp", SettingsLocalizationFolderText);
        Target("scale", "interface", "Settings.TextSize", "Settings.InterfaceHelp", InterfaceTextScaleSlider);
        Target("window", "interface", "Settings.WindowStartup", "Settings.InterfaceHelp", WindowStartupModeComboBox);
        Target("voice", "voice", "Settings.CoreVoiceEnabled", "Settings.CoreVoiceHelp", CoreVoiceEnabledCheckBox);
        Target("voice-notifications", "voice", "VoiceNotifications.Title", "VoiceNotifications.Help", _voiceNotificationSettings);
        Target("dictation", "voice", "Dictation.Title", "Dictation.SettingsHelp", _dictationSettings);
        Target("provider", "voice", "Settings.CoreVoiceProvider", "Settings.CoreVoiceHelp", CoreVoiceProviderComboBox);
        Target("volume", "voice", "Settings.CoreVoiceVolume", "Settings.CoreVoiceHelp", CoreVoiceVolumeSlider);
        Target("rate", "voice", "Settings.CoreVoiceRate", "Settings.CoreVoiceHelp", CoreVoiceRateSlider);
        Target("voice-test", "voice", "Settings.CoreVoiceTest", "Settings.CoreVoiceTestTooltip", CoreVoiceTestButton);
        Target("autonomy", "models", "Settings.CoreAutonomyTime", "Settings.CoreAutonomyHelp", CoreAutonomyTimeSlider);
        Target("library", "models", "Models.Library.Title", "Models.Library.Help", ManagedModelSearchBox);
        Target("models-refresh", "models", "Models.Library.Refresh", "Models.Library.Help", RefreshManagedModelsButton);
        Target("models-filter", "models", "Models.Library.SearchHint", "Models.Library.Help", ManagedModelFilterComboBox);
        Target("processing", "components", "Components.ProcessingTitle", "Components.ProcessingHelp", ProcessingComponentsExpander);
        Target("viewers", "components", "Components.ViewersTitle", "Components.ViewersHelp", ViewerComponentsExpander);
        Target("internal-viewers", "components", "Components.PreferInternal", "Components.ViewersHelp", PreferInternalViewersCheckBox);
        Target("download-components", "components", "Components.DownloadSelected", "Components.ProcessingHelp", DownloadSelectedComponentsButton);
        Target("verify-components", "components", "Components.VerifyInstalled", "Components.ProcessingHelp", VerifyInstalledComponentsButton);
        Target("download-viewers", "components", "Components.DownloadSelectedViewers", "Components.ViewersHelp", DownloadSelectedViewersButton);
        Target("verify-viewers", "components", "Components.VerifyViewers", "Components.ViewersHelp", VerifyInstalledViewersButton);
        Target("licenses", "components", "licenses.title", "Settings.Navigation.components.Help", ComponentLicensesButton);
        Target("engine-sets", "engines", "EngineSets.Title", "EngineSets.Help", _engineSets);
        Target("connections", "downloads", "Settings.ModelDownloadConnections", "Settings.ModelDownloadsHelp", ModelDownloadConnectionsComboBox);
        Target("model-storage", "downloads", "ModelStorage.Title", "ModelStorage.Help", storageCard);
        Target("utilities", "utilities", "Capture.Title", "Capture.Description", utilities);
        Target("pc-inspector", "diagnostics", "Inspector.Title", "Inspector.Help", _inspectorSwitch);
        Target("stand-checks", "diagnostics", "Stand.Title", "Stand.Help", checks);
        Target("voluntary-reports", "diagnostics", "Reports.Title", "Reports.Help", reports);
        Target("logging", "diagnostics", "Diagnostics.Literary.Enabled", "Diagnostics.Literary.Hint", DetailedLiteraryDiagnosticsCheckBox);
        Target("logs", "diagnostics", "Diagnostics.Literary.Open", "Diagnostics.Literary.Hint", OpenLiteraryDiagnosticsButton);
        Target("processes", "diagnostics", "Processes.Title", "Settings.Navigation.diagnostics.Help", OpenProcessesButton);
        Target("about", "about", "About.Title", "Settings.Navigation.about.Help", aboutButton);
        ApplySettingsWorkspaceLocalization();
        SettingsNavigator.RestoreSection(_appSettings.Behavior.LastSettingsSection);
        SettingsPage.SizeChanged += (_, _) => UpdateSettingsCompactLayout();
        InterfaceTextScaleSlider.ValueChanged += (_, _) => UpdateSettingsCompactLayout();
    }

    private void UpdateSettingsCompactLayout()
    {
        if (SettingsPage.ActualHeight <= 0) return;
        bool compact = SettingsPage.ActualHeight < 520;
        SettingsDescriptionText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        SettingsTitleText.FontSize = (compact ? 24 : 32) * _effectiveTypographyScale;
        SettingsPage.RowDefinitions[1].Height = new(compact ? 12 : 22);
    }

    private void ApplySettingsWorkspaceLocalization()
    {
        if (_settingsCards is null) return;
        _refreshingSettingsWorkspace = true;
        try
        {
            _settingsCards.RefreshLocalization();
            RefreshAutostartSetting();
            RefreshImageShellIntegrationSetting();
            if (_autoResumeSwitch is not null) _autoResumeSwitch.IsChecked = _appSettings.Behavior.AutoResumeBackgroundOperation;
            _closeBehavior.ItemsSource = new[] { L("Settings.Behavior.Ask"), L("Settings.Behavior.Exit"), L("Settings.Behavior.Tray") };
            _closeBehavior.SelectedIndex = _appSettings.Behavior.AskBeforeClosing ? 0 : _appSettings.Behavior.CloseToTray ? 2 : 1;
            System.Windows.Automation.AutomationProperties.SetName(_closeBehavior, L("Settings.Behavior.Close"));
            if (_settingsThemeButton is not null) _settingsThemeButton.Content = L(_isDarkTheme ? "Theme.SwitchToLight" : "Theme.SwitchToDark");
            SettingsNavigator.RefreshLocalization();
            _applicationTray?.RefreshLocalization();
            RefreshCaptureLocalization();
            RefreshDictationSettings();
            RefreshDictation();
            RefreshGenerationSettings();
            RefreshInspectorSettings();
            _engineSets.Localize(L);
            _modelStorageRelocation?.Localize(L);
            RefreshEngineSetIndicator();
        }
        finally { _refreshingSettingsWorkspace = false; }
    }

    private void OpenApplicationUpdates() => ApplicationUpdates_Click(this, new RoutedEventArgs());
}
