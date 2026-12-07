using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.VideoEditor;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace AIHub;

public partial class MainWindow
{
    private static string FirstLaunchJournalPath => Path.Combine(AppDataPaths.BaseDirectory, "first-launch.json");
    private FirstLaunchJournal? _firstLaunch;
    private bool _firstLaunchDownloading;
    private CancellationTokenSource? _firstLaunchCancellation;
    private bool _firstLaunchFromSettings;
    private IReadOnlyList<FirstLaunchOption> _firstLaunchPackages = [];
    private TextBlock? _firstLaunchError;
    private WrapPanel? _firstLaunchFooter;

    private string FT(string key) => L("FirstLaunch." + key);
    private string FTF(string key, params object[] args) => LF("FirstLaunch." + key, args);

    private void RouteAfterStartup()
    {
        ReconfigureButton.Visibility = Visibility.Collapsed;
        if (!IsVisible || _firstLaunchDownloading || FirstLaunchHost.Visibility == Visibility.Visible ||
            WelcomePage.Visibility != Visibility.Visible) return;
        try { _firstLaunch ??= SetupConfigurationFile.Read<FirstLaunchJournal>(FirstLaunchJournalPath); }
        catch (SetupConfigurationReadException error)
        {
            StatusText.Text = FTF("Error", error.ConfigurationPath, error.InnerException?.GetType().Name ?? error.GetType().Name);
            return;
        }
        if (_storageConfigurationError is not null || _setupStateError is not null) return;
        if (!_appState.HasCompletedSetup) { OpenFirstLaunchWizard(); return; }
        switch (_firstLaunch?.Phase)
        {
            case "folders": OpenFirstLaunchWizard(); break;
            case "directions": ShowFirstLaunchDirections(); break;
            case "packages": _ = ShowFirstLaunchPackagesAsync(); break;
            case "profile": ShowFirstLaunchProfile(); break;
            case "review": _ = ShowFirstLaunchDownloadReviewAsync(resume: false); break;
            case "download": _ = ShowFirstLaunchDownloadReviewAsync(resume: true); break;
        }
    }

    private void OpenFirstLaunchWizard(bool fromSettings = false)
    {
        if (_storageConfigurationError is not null || _setupStateError is not null)
        {
            OpenSetupWindow(regeneratePassport: false);
            return;
        }
        _firstLaunchFromSettings = fromSettings;
        _firstLaunch ??= new();
        ShowFirstLaunchFolders();
    }

    private StackPanel FirstLaunchPage(string title, string description)
    {
        var page = new StackPanel { MaxWidth = 1180, Margin = new Thickness(30, 24, 30, 20) };
        page.Children.Add(new TextBlock { Text = FT(title), FontSize = 28, FontWeight = FontWeights.SemiBold });
        var details = new TextBlock { Text = FT(description), Margin = new Thickness(0, 8, 0, 20), TextWrapping = TextWrapping.Wrap };
        details.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        page.Children.Add(details);
        _firstLaunchError = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
            Margin = new Thickness(0, 0, 0, 12), FontWeight = FontWeights.SemiBold };
        AutomationProperties.SetAutomationId(_firstLaunchError, "FirstLaunch.Error");
        page.Children.Add(_firstLaunchError);
        _firstLaunchFooter = new WrapPanel { Margin = new Thickness(30, 12, 30, 4), MaxWidth = 1180 };
        var footer = new Border { Child = _firstLaunchFooter, BorderThickness = new Thickness(0, 1, 0, 0) };
        footer.SetResourceReference(Border.BorderBrushProperty, "LineBrush");
        DockPanel.SetDock(footer, Dock.Bottom);
        var scroll = new ScrollViewer { Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/LiteraryScrollResources.xaml", UriKind.Relative)
        });
        var layout = new DockPanel();
        layout.Children.Add(footer);
        layout.Children.Add(scroll);
        var surface = new Border { Child = layout };
        surface.SetResourceReference(Border.BackgroundProperty, "WindowBackgroundBrush");
        surface.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "TextPrimaryBrush");
        FirstLaunchHost.Content = surface;
        FirstLaunchHost.Visibility = Visibility.Visible;
        WelcomePage.Visibility = Visibility.Collapsed;
        return page;
    }

    private Button FirstLaunchButton(string text, string id, Action action, bool primary = false)
    {
        var button = new Button { Content = FT(text), Margin = new Thickness(0, 0, 8, 8), MinWidth = 110 };
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        AutomationProperties.SetAutomationId(button, "FirstLaunch." + id);
        button.Click += (_, _) => action();
        return button;
    }

    private WrapPanel FirstLaunchActions() => _firstLaunchFooter!;

    private static void ThemeFirstLaunchInput(TextBox field)
    {
        field.SetResourceReference(TextBox.ForegroundProperty, "TextPrimaryBrush");
        field.SetResourceReference(TextBox.CaretBrushProperty, "TextPrimaryBrush");
        field.SetResourceReference(TextBox.BackgroundProperty, "SecondaryButtonBackgroundBrush");
        field.SetResourceReference(TextBox.BorderBrushProperty, "LineBrush");
        field.Padding = new Thickness(8, 2, 8, 2);
    }

    private void ShowFirstLaunchFolders()
    {
        var page = FirstLaunchPage("Folders.Title", "Folders.Help");
        var models = AddFirstLaunchFolder(page, "Models", _storageSettings.Models.Locations.FirstOrDefault()?.Path
            ?? FirstLaunchPlan.DefaultModelPath());
        var fields = FirstLaunchPlan.Directions.ToDictionary(kind => kind, kind =>
        {
            var stored = kind == ResultKind.ThreeD
                ? _storageSettings.ResultFolders.GetValueOrDefault(kind) : _storageSettings.ResultFolder(kind);
            return AddFirstLaunchFolder(page, kind.ToString(), stored ?? FirstLaunchPlan.DefaultResultPath(kind));
        });
        var actions = FirstLaunchActions();
        actions.Children.Add(FirstLaunchButton(_firstLaunchFromSettings ? "Save" : "Next", "Folders.Next", () =>
        {
            string path = models.Text;
            try
            {
                var previousDefault = _storageSettings.Results.Locations.FirstOrDefault()?.Path;
                var normalizedModel = AcceptFirstLaunchFolder(path);
                var normalizedResults = new Dictionary<ResultKind, string>();
                foreach (var (kind, field) in fields)
                {
                    path = field.Text;
                    normalizedResults[kind] = AcceptFirstLaunchFolder(path);
                }
                var copy = new StorageSettings
                {
                    Models = new StorageCategorySettings
                    {
                        Locations = OrderedPaths(normalizedModel, _storageSettings.Models.Locations)
                    },
                    Results = new StorageCategorySettings
                    {
                        Locations = OrderedPaths(previousDefault ?? normalizedResults[ResultKind.Documents], _storageSettings.Results.Locations)
                    },
                    ResultFolders = normalizedResults
                };
                _storageSettingsStore.Save(copy);
                _storageSettings = copy;
                if (!_firstLaunchFromSettings) SaveFirstLaunchPhase("directions");
                _appState.HasCompletedSetup = true;
                _appStateStore.Save(_appState);
                _appSettings.MusicOutputFolder = normalizedResults[ResultKind.Music];
                _appSettings.ImageGeneration.Folder = normalizedResults[ResultKind.Images];
                _appSettingsStore.Save(_appSettings);
                LoadStorageSettingsIntoControls();
                UpdateStorageSteps();
                UpdatePrimaryActionButton();
                if (_firstLaunchFromSettings)
                {
                    CloseFirstLaunchPage();
                    ShowSettingsPage();
                }
                else
                {
                    ShowFirstLaunchDirections();
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                FirstLaunchError(FTF("Folders.Error", path, error.GetType().Name));
            }
        }, primary: true));
        if (_firstLaunchFromSettings)
            actions.Children.Add(FirstLaunchButton("Back", "Folders.Back", () => { CloseFirstLaunchPage(); ShowSettingsPage(); }));
    }

    private static List<StorageLocationSettings> OrderedPaths(string first, IEnumerable<StorageLocationSettings> existing) =>
        new[] { first }.Concat(existing.Select(location => location.Path))
            .Distinct(StringComparer.OrdinalIgnoreCase).Select(path => new StorageLocationSettings { Path = path }).ToList();

    private static string AcceptFirstLaunchFolder(string path)
    {
        if (!Path.IsPathFullyQualified(path.Trim())) throw new ArgumentException("Expected an absolute path.");
        var full = Path.GetFullPath(path.Trim());
        Directory.CreateDirectory(full);
        using (File.Create(Path.Combine(full, ".lopata-write-" + Guid.NewGuid().ToString("N")),
                   4096, FileOptions.DeleteOnClose)) { }
        return full;
    }

    private TextBox AddFirstLaunchFolder(StackPanel page, string id, string path)
    {
        var row = new Grid { Margin = new Thickness(0, 2, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(176) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var label = new TextBlock { Text = FT("Kind." + id), VerticalAlignment = VerticalAlignment.Center };
        var input = new TextBox { Text = path, MinHeight = 32, VerticalContentAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 10, 0) };
        ThemeFirstLaunchInput(input);
        AutomationProperties.SetName(input, label.Text);
        AutomationProperties.SetAutomationId(input, "FirstLaunch.Path." + id);
        Grid.SetColumn(input, 1);
        var browse = FirstLaunchButton("Browse", "Browse." + id, () =>
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog { Title = label.Text };
            if (Directory.Exists(input.Text)) dialog.InitialDirectory = input.Text;
            if (dialog.ShowDialog(this) == true) input.Text = dialog.FolderName;
        });
        browse.Margin = new Thickness(0);
        browse.Height = 32;
        browse.Padding = new Thickness(10, 4, 10, 4);
        Grid.SetColumn(browse, 2);
        row.Children.Add(label); row.Children.Add(input); row.Children.Add(browse);
        page.Children.Add(row);
        return input;
    }

    private void ShowFirstLaunchDirections()
    {
        var page = FirstLaunchPage("Directions.Title", "Directions.Help");
        var journal = _firstLaunch!;
        var confirmed = journal.DownloadEverything;
        var manual = journal.DirectionsBeforeEverything ?? journal.Directions;
        var options = FirstLaunchPlan.Directions.ToDictionary(kind => kind,
            kind => FirstLaunchCheck(page, "Direction." + kind, FT("Kind." + kind), confirmed || manual.Contains(kind)));
        var fullSelection = new StackPanel();
        var everything = FirstLaunchCheck(fullSelection, "Directions.Everything", FT("Packages.Everything"), confirmed);
        var note = new TextBlock
        {
            Text = FT("Directions.Everything.Note"), FontSize = 16, FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap
        };
        note.SetResourceReference(TextBlock.ForegroundProperty, "FirstLaunchDownloadAllBrush");
        fullSelection.Children.Add(note);
        var fullSelectionFrame = new Border
        {
            Child = fullSelection, BorderThickness = new Thickness(1), Padding = new Thickness(9, 3, 9, 5),
            Margin = new Thickness(0, 16, 0, 6), HorizontalAlignment = System.Windows.HorizontalAlignment.Left
        };
        fullSelectionFrame.SetResourceReference(Border.BorderBrushProperty, "FirstLaunchDownloadAllBrush");
        page.Children.Add(fullSelectionFrame);
        var actions = FirstLaunchActions();
        actions.Children.Add(FirstLaunchButton("Back", "Directions.Back", ShowFirstLaunchFolders));
        var next = FirstLaunchButton("Next", "Directions.Next", () =>
        {
            journal.Directions = ReadDirections();
            journal.DownloadEverything = confirmed;
            journal.DirectionsBeforeEverything = confirmed ? manual : null;
            journal.ApprovedCatalogItems = [];
            if (confirmed)
            {
                SaveFirstLaunchPhase("profile");
                ShowFirstLaunchProfile();
                return;
            }
            SaveFirstLaunchPhase("packages");
            _ = ShowFirstLaunchPackagesAsync();
        }, primary: true);
        actions.Children.Add(next);

        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock
        {
            Text = FT("Directions.Everything.Confirm"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12)
        });
        var confirmation = new Border { Child = panel, CornerRadius = new CornerRadius(8) };
        var cancel = FirstLaunchButton("Review.Everything.Cancel", "ConfirmEverything.Cancel", () =>
        {
            everything.IsChecked = false;
            everything.Focus();
        });
        var accept = FirstLaunchButton("Directions.Everything.Accept", "ConfirmEverything.Accept", () =>
        {
            manual = ReadDirections();
            confirmed = true;
            UpdateDirections();
            next.Focus();
        }, primary: true);
        var confirmationActions = new WrapPanel();
        confirmationActions.Children.Add(cancel);
        confirmationActions.Children.Add(accept);
        panel.Children.Add(confirmationActions);
        confirmation.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        AutomationProperties.SetAutomationId(confirmation, "FirstLaunch.ConfirmEverything");
        page.Children.Add(confirmation);

        everything.Checked += (_, _) =>
        {
            UpdateDirections();
            confirmation.BringIntoView();
            cancel.Focus();
        };
        everything.Unchecked += (_, _) =>
        {
            if (confirmed)
            {
                foreach (var (kind, option) in options)
                    option.IsChecked = manual.Contains(kind);
            }
            confirmed = false;
            UpdateDirections();
        };
        UpdateDirections();

        ResultKind[] ReadDirections() => options.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key).ToArray();

        void UpdateDirections()
        {
            foreach (var option in options.Values)
            {
                if (confirmed) option.IsChecked = true;
                option.IsEnabled = !confirmed;
                option.Opacity = confirmed ? 0.62 : 1;
            }
            var pending = everything.IsChecked == true && !confirmed;
            confirmation.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
            next.Visibility = pending ? Visibility.Collapsed : Visibility.Visible;
        }
    }

    private CheckBox FirstLaunchCheck(StackPanel page, string id, string name, bool enabled)
    {
        var field = new CheckBox { Content = name, IsChecked = enabled, Margin = new Thickness(0, 4, 0, 4) };
        field.SetResourceReference(CheckBox.ForegroundProperty, "TextPrimaryBrush");
        AutomationProperties.SetAutomationId(field, "FirstLaunch." + id);
        page.Children.Add(field);
        return field;
    }

    private async Task ShowFirstLaunchPackagesAsync()
    {
        var page = FirstLaunchPage("Packages.Title", "Packages.Loading");
        try
        {
            var directions = _firstLaunch!.Directions;
            var (options, parts) = await Task.Run(() =>
            {
                var recommended = FirstLaunchPlan.RecommendForStartup(directions, _lastPassport, _componentManager);
                return (recommended, FirstLaunchPlan.Inspect(_componentManager, _coreModelManager, _storageSettings, recommended));
            });
            page = FirstLaunchPage("Packages.Title", "Packages.Help");
            var recommendations = new StackPanel();
            page.Children.Add(recommendations);
            if (!FirstLaunchPlan.SupportsCore(_lastPassport))
                recommendations.Children.Add(new TextBlock { Text = FT("Packages.Lite"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
            var selections = new Dictionary<FirstLaunchOption, CheckBox>();
            foreach (var option in options)
            {
                var members = FirstLaunchPlan.PartIds(option).Select(id => parts[id]).ToArray();
                var candidate = new StackPanel { Margin = new Thickness(14, 8, 14, 8) };
                var panel = new Border { Child = candidate, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 0, 8) };
                panel.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
                recommendations.Children.Add(panel);
                var fresh = !_firstLaunch.MadePackageSelection && _firstLaunch.Packages.Length == 0;
                selections[option] = FirstLaunchCheck(candidate, "Package." + option.Id, FT("Package." + option.Id),
                    option.Required || _firstLaunch.Packages.Contains(option.Id) || (fresh &&
                    (option.Id == FirstLaunchPlan.IslandVoice || option.Direction is not null &&
                        options.First(item => item.Direction == option.Direction) == option)));
                selections[option].IsEnabled = !option.Required;
                var approximate = members.Any(member => member.Estimated) ? "≈ " : "";
                var information = FTF("Packages.Item", FT("Package." + option.Id + ".Help"),
                    FormatBytes(members.Sum(FirstLaunchPlan.Remaining)), approximate + FormatBytes(members.Sum(member => member.InstalledBytes)));
                candidate.Children.Add(new TextBlock { Text = information, TextWrapping = TextWrapping.Wrap });
                var composition = new StackPanel { Margin = new Thickness(18, 3, 0, 0) };
                foreach (var member in members)
                    composition.Children.Add(new TextBlock
                    {
                        Text = member.Name + (member.Available ? FT("Packages.ReadySuffix") : ""),
                        TextWrapping = TextWrapping.Wrap
                    });
                var details = new Expander
                {
                    Header = FT("Packages.Details"),
                    Content = composition,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                details.SetResourceReference(Expander.ForegroundProperty, "TextSecondaryBrush");
                AutomationProperties.SetAutomationId(details, "FirstLaunch.Package.Details." + option.Id);
                candidate.Children.Add(details);
            }
            if (_firstLaunch.Directions.Contains(ResultKind.ThreeD))
            {
                var planned = new TextBlock { Text = FT("Packages.ThreeDPlanned"), TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetAutomationId(planned, "FirstLaunch.Packages.ThreeDPlanned");
                recommendations.Children.Add(planned);
            }
            var aggregate = new TextBlock { Margin = new Thickness(0, 10, 0, 0), FontWeight = FontWeights.SemiBold };
            AutomationProperties.SetAutomationId(aggregate, "FirstLaunch.Package.Total");
            recommendations.Children.Add(aggregate);
            void RefreshTotal()
            {
                var chosen = selections.Where(pair => pair.Value.IsChecked == true).Select(pair => pair.Key);
                var unique = chosen.SelectMany(FirstLaunchPlan.PartIds).Distinct().Select(id => parts[id]).ToArray();
                var approximate = unique.Any(item => item.Estimated) ? "≈ " : "";
                aggregate.Text = FTF("Packages.Totals", FormatBytes(unique.Sum(FirstLaunchPlan.Remaining)),
                    approximate + FormatBytes(unique.Sum(part => part.InstalledBytes)));
            }
            foreach (var toggle in selections.Values)
            {
                toggle.Checked += (_, _) => RefreshTotal();
                toggle.Unchecked += (_, _) => RefreshTotal();
            }
            RefreshTotal();
            var actions = FirstLaunchActions();
            actions.Children.Add(FirstLaunchButton("Back", "Packages.Back", ShowFirstLaunchDirections));
            actions.Children.Add(FirstLaunchButton("Next", "Packages.Next", () =>
            {
                _firstLaunch.Packages = selections.Where(pair => !pair.Key.Required && pair.Value.IsChecked == true)
                    .Select(pair => pair.Key.Id).ToArray();
                _firstLaunch.MadePackageSelection = true;
                SaveFirstLaunchPhase("profile");
                ShowFirstLaunchProfile();
            }, primary: true));
        }
        catch (Exception error)
        {
            FirstLaunchError(FTF("Error", FT("Packages.Title"), error.GetType().Name));
            FirstLaunchActions().Children.Add(FirstLaunchButton("Back", "Packages.Back", ShowFirstLaunchDirections));
        }
    }

    private void ShowFirstLaunchProfile()
    {
        var page = FirstLaunchPage("Profile.Title", "Profile.Help");
        var name = AddProfileField("Name", _userProfile.DisplayName);
        var city = AddProfileField("City", _userProfile.Location.City);
        var actions = FirstLaunchActions();
        actions.Children.Add(FirstLaunchButton("Back", "Profile.Back", ReturnToFirstLaunchSelection));
        actions.Children.Add(FirstLaunchButton("Skip", "Profile.Skip", ContinueToReview));
        actions.Children.Add(FirstLaunchButton("Next", "Profile.Next", () =>
        {
            try
            {
                _userProfile.DisplayName = name.Text.Trim();
                if (!string.IsNullOrWhiteSpace(city.Text))
                {
                    _userProfile.Location.City = city.Text.Trim();
                    _userProfile.Location.Mode = "manual";
                }
                _userProfileStore.Save(_userProfile);
                LoadProfileIntoControls();
                UpdateProfileButtonState();
                ContinueToReview();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { FirstLaunchError(FTF("Error", FT("Profile.Title"), error.GetType().Name)); }
        }, primary: true));

        TextBox AddProfileField(string id, string value)
        {
            var label = FT("Profile." + id);
            page.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 8, 0, 4) });
            var field = new TextBox { Text = value, MinHeight = 32, MaxWidth = 430,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left, Width = 430 };
            ThemeFirstLaunchInput(field);
            AutomationProperties.SetName(field, label);
            AutomationProperties.SetAutomationId(field, "FirstLaunch.Profile." + id);
            page.Children.Add(field);
            return field;
        }

        void ContinueToReview()
        {
            SaveFirstLaunchPhase("review");
            _ = ShowFirstLaunchDownloadReviewAsync(resume: false);
        }
    }

    private async Task ShowFirstLaunchDownloadReviewAsync(bool resume)
    {
        var page = FirstLaunchPage(resume ? "Resume.Title" : "Review.Title", "Review.Help");
        try
        {
            var all = _firstLaunch!.DownloadEverything;
            var choices = all ? [] : await Task.Run(() => FirstLaunchPlan.RecommendForStartup(_firstLaunch.Directions,
                    _lastPassport, _componentManager)
                .Where(option => option.Required || _firstLaunch.Packages.Contains(option.Id)).ToArray());
            _firstLaunchPackages = choices;
            var parts = await InspectFirstLaunchDownloadsAsync(all);
            foreach (var choice in choices)
                page.Children.Add(new TextBlock { Text = FT("Package." + choice.Id), Margin = new Thickness(0, 0, 0, 7) });
            var size = FormatBytes(parts.Values.Sum(FirstLaunchPlan.Remaining));
            if (all)
            {
                var summary = new TextBlock { Text = FTF("Review.Everything", parts.Count,
                    parts.Values.Count(part => !part.Available), size), TextWrapping = TextWrapping.Wrap };
                AutomationProperties.SetAutomationId(summary, "FirstLaunch.Review.Everything");
                page.Children.Add(summary);
                var details = new Expander
                {
                    Header = FT("Review.Everything.Details"), Margin = new Thickness(0, 10, 0, 0)
                };
                AutomationProperties.SetAutomationId(details, "FirstLaunch.Review.Everything.Details");
                details.SetResourceReference(Expander.ForegroundProperty, "TextSecondaryBrush");
                details.Expanded += (_, _) => details.Content ??= new TextBlock
                {
                    Text = string.Join(Environment.NewLine, parts.Values.OrderBy(part => part.Name).Select(part =>
                        part.Name + " · " + (part.Available ? FT("Packages.ReadySuffix").Trim() : FormatBytes(FirstLaunchPlan.Remaining(part))))),
                    TextWrapping = TextWrapping.Wrap
                };
                page.Children.Add(details);
            }
            else
            {
                var approximate = parts.Values.Any(part => part.Estimated) ? "≈ " : "";
                page.Children.Add(new TextBlock { Text = FTF("Packages.Totals", size,
                    approximate + FormatBytes(parts.Values.Sum(part => part.InstalledBytes))), TextWrapping = TextWrapping.Wrap });
            }
            var actions = FirstLaunchActions();
            actions.Children.Add(FirstLaunchButton("Back", "Review.Back", ReturnToFirstLaunchSelection));
            actions.Children.Add(FirstLaunchButton(parts.Count == 0 ? "Open" : "Later", "Review.Later", () =>
                FinishFirstLaunch(keepDownload: resume)));
            if (parts.Count > 0)
                actions.Children.Add(FirstLaunchButton(resume ? "Resume.Button" : "Download.Button", "Review.Download",
                    () => _ = RunFirstLaunchDownloadsAsync(parts), primary: true));
        }
        catch (Exception error)
        {
            FirstLaunchError(FTF("Error", FT("Review.Title"), error.GetType().Name));
            FirstLaunchActions().Children.Add(FirstLaunchButton("Back", "Review.Back", ReturnToFirstLaunchSelection));
        }
    }

    private void ReturnToFirstLaunchSelection()
    {
        if (_firstLaunch!.DownloadEverything)
        {
            ShowFirstLaunchDirections();
            return;
        }
        _ = ShowFirstLaunchPackagesAsync();
    }

    private async Task<Dictionary<string, FirstLaunchPart>> InspectFirstLaunchDownloadsAsync(bool all)
    {
        var parts = await Task.Run(() => all
            ? FirstLaunchFullCatalog.Inspect(_componentManager, _coreModelManager, _toolModelManager, _storageSettings)
            : FirstLaunchPlan.Inspect(_componentManager, _coreModelManager, _storageSettings, _firstLaunchPackages));
        if (!all) return parts;
        foreach (var part in await Task.Run(() => FirstLaunchScenarioDownloads.InspectAsync(_backgroundLifetime.Token)))
            parts[part.Id] = part;
        foreach (var engine in await EngineSetService.Shared.InspectFirstLaunchDownloadsAsync(_backgroundLifetime.Token))
            parts.Add(engine.Id, engine);
        if (_firstLaunch!.Phase == "download" && _firstLaunch.ApprovedCatalogItems.Length > 0)
        {
            var approved = _firstLaunch.ApprovedCatalogItems.ToHashSet(StringComparer.Ordinal);
            return parts.Where(pair => approved.Contains(pair.Key)).ToDictionary();
        }
        return parts;
    }

    private async Task RunFirstLaunchDownloadsAsync(Dictionary<string, FirstLaunchPart>? reviewed = null)
    {
        if (_firstLaunchDownloading) return;
        _firstLaunchDownloading = true;
        try
        {
            var all = _firstLaunch!.DownloadEverything;
            var inventory = reviewed ?? await InspectFirstLaunchDownloadsAsync(all);
            await Task.Run(() => FirstLaunchPlan.RequireSpace(inventory.Values));
            if (all) _firstLaunch.ApprovedCatalogItems = inventory.Keys.ToArray();
            SaveFirstLaunchPhase("download");
            FirstLaunchHost.Visibility = Visibility.Collapsed;
            ApplicationWorkspace.Visibility = Visibility.Collapsed;
            StartupTerminal.UseDownloadMode(true);
            StartupTerminal.ShowSummary("FirstLaunch.Download.Active");
            StartupTerminal.SetDownloadPause(true);
            StartupTerminal.Visibility = Visibility.Visible;
            using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_backgroundLifetime.Token);
            _firstLaunchCancellation = cancellation;
            var token = cancellation.Token;
            var pending = inventory.Values.Where(part => !part.Available).ToArray();
            var failures = 0;
            if (all && pending.Length > 0)
                await ComponentLicenseGate.EnsureAsync(pending.SelectMany(FirstLaunchFullCatalog.LicenseIds).Distinct().ToArray(), token);
            foreach (var ready in inventory.Values.Where(part => part.Available))
                StartupTerminal.Report("Acquisition", StartupStepState.Skipped, 0, FTF("Download.Existing", ready.Name));
            foreach (var part in pending)
            {
                token.ThrowIfCancellationRequested();
                StartupTerminal.Report("Acquisition", StartupStepState.Running, 0, FTF("Download.Part", part.Name, part.Source));
                var lastStage = "";
                var lastPercent = -5;
                void Progress(long bytes, long total, string stage)
                {
                    if (!_firstLaunchDownloading || !StartupTerminal.IsVisible) return;
                    var percent = total > 0 ? (int)Math.Clamp(100d * bytes / total, 0, 99) : 0;
                    if (stage == lastStage && percent < lastPercent + 5) return;
                    lastStage = stage;
                    lastPercent = percent;
                    var phase = stage is "verifying" or "extracting" or "installing" ? stage : "downloading";
                    StartupTerminal.Report("Acquisition", StartupStepState.Running, percent,
                        FTF("Download." + phase, part.Name, FormatBytes(bytes), FormatBytes(total)));
                }
                try
                {
                    await AcquireFirstLaunchPartAsync(part, all, Progress, token);
                }
                catch (Exception error) when (all && error is not OperationCanceledException and not WorkspaceCapacityException)
                {
                    failures++;
                    StartupTerminal.Report("Acquisition", StartupStepState.Failed, 0, FTF("Download.ItemFailed", part.Name, error.Message));
                    continue;
                }
                await Dispatcher.Yield(DispatcherPriority.Background);
                StartupTerminal.Report("Acquisition", StartupStepState.Completed, 100,
                    FTF(part.SystemInstaller ? "Download.InstallerReady" : "Download.Done", part.Name));
            }
            if (failures != 0)
            {
                ReportFirstLaunchDownloadFailure(FTF("Download.SomeFailed", failures));
                return;
            }
            StartupTerminal.ShowSummary("FirstLaunch.Download.Complete");
            await Dispatcher.Yield(DispatcherPriority.Background);
            FinishFirstLaunch(keepDownload: false);
        }
        catch (WorkspaceCapacityException error)
        {
            ReportFirstLaunchDownloadFailure(error.Localize(L));
        }
        catch (OperationCanceledException) when (_backgroundLifetime.IsCancellationRequested) { }
        catch (OperationCanceledException)
        {
            StartupTerminal.SetDownloadPause(false);
            StartupTerminal.Report("Acquisition", StartupStepState.Cancelled, 0, FT("Download.Paused"));
            StartupTerminal.ShowSummary("FirstLaunch.Download.Paused", offerRecovery: true);
        }
        catch (Exception error)
        {
            ReportFirstLaunchDownloadFailure(FTF("Error", FT("Download.Title"), error.GetType().Name));
        }
        finally
        {
            _firstLaunchCancellation = null;
            _firstLaunchDownloading = false;
        }
    }

    private async Task AcquireFirstLaunchPartAsync(FirstLaunchPart part, bool all,
        Action<long, long, string> report, CancellationToken token)
    {
        var coreProgress = new Progress<CoreModelDownloadProgress>(item => report(item.DownloadedBytes, item.TotalBytes, item.Stage));
        if (part.Id == FirstLaunchPlan.Core)
        {
            await _coreModelManager.DownloadAsync(_storageSettings, coreProgress, token);
            return;
        }
        if (part.Id == FirstLaunchFullCatalog.Reranker)
        {
            await _toolModelManager.EnsureRerankerDownloadedAsync(_storageSettings, coreProgress, token);
            return;
        }
        var managedProgress = new Progress<ManagedModelDownloadProgress>(item => report(item.DownloadedBytes, item.TotalBytes, item.Stage));
        if (part.Id.StartsWith(FirstLaunchFullCatalog.EngineSetPrefix, StringComparison.Ordinal))
        {
            await EngineSetService.Shared.DownloadAsync(part.Id[FirstLaunchFullCatalog.EngineSetPrefix.Length..], managedProgress, token);
            return;
        }
        var connections = _appSettings.ModelDownloads?.MaximumParallelConnections ?? 0;
        if (part.ScenarioAsset is { } scenario)
        {
            await scenario.Acquire(connections, managedProgress, token);
            return;
        }
        if (part.Id == FirstLaunchPlan.Kitten)
        {
            using var preparation = new VideoModelPreparation { ParallelConnections = connections };
            if (!await preparation.PrepareAsync(part.InstallFolder, FirstLaunchPlan.KittenNeed(), true, managedProgress, token))
                throw new IOException(part.Name);
            return;
        }
        if (part.Card is { } card)
        {
            var store = new ManagedModelLibraryStore();
            store.Upsert(card);
            using var acquisition = new ManagedModelAcquisitionService(store) { MaximumParallelConnections = connections };
            var state = await acquisition.DownloadAsync(card.ModelArtifactId, managedProgress, token);
            if (state.Status != ManagedModelStatuses.Installed) throw new IOException(state.LastError);
            return;
        }
        var progress = new Progress<ComponentDownloadProgress>(item => report(item.DownloadedBytes, item.TotalBytes, item.Stage));
        var status = all
            ? await _componentManager.DownloadCatalogItemAsync(ComponentCatalog.Find(part.Id)!, progress, token)
            : await _componentManager.DownloadAndInstallAsync(part.Id, progress, token);
        if (!status.IsSelfAvailable && !(part.SystemInstaller && File.Exists(status.Record.DownloadPath)))
            throw new IOException(status.Record.LastError);
    }

    private void ReportFirstLaunchDownloadFailure(string text)
    {
        if (!StartupTerminal.IsVisible) { FirstLaunchError(text); return; }
        StartupTerminal.SetDownloadPause(false);
        StartupTerminal.Report("Acquisition", StartupStepState.Failed, 0, text);
        StartupTerminal.ShowSummary("FirstLaunch.Download.Failed", offerRecovery: true);
    }

    private void SaveFirstLaunchPhase(string phase)
    {
        _firstLaunch ??= new();
        _firstLaunch.Phase = phase;
        SetupConfigurationFile.Save(FirstLaunchJournalPath, _firstLaunch, recover: false);
    }

    private void FinishFirstLaunch(bool keepDownload)
    {
        if (!keepDownload) SaveFirstLaunchPhase("finished");
        StartupTerminal.SetDownloadPause(false);
        StartupTerminal.Visibility = Visibility.Collapsed;
        ApplicationWorkspace.Visibility = Visibility.Visible;
        CloseFirstLaunchPage();
        ShowWorkStartPage();
    }

    private void CloseFirstLaunchPage()
    {
        FirstLaunchHost.Visibility = Visibility.Collapsed;
        FirstLaunchHost.Content = null;
        _firstLaunchError = null;
        _firstLaunchFooter = null;
    }

    private void FirstLaunchError(string text)
    {
        if (_firstLaunchError is null) return;
        _firstLaunchError.Text = text;
        _firstLaunchError.Visibility = Visibility.Visible;
    }
}
