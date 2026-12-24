using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using AIHub.Services.VisualScenario;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using ListBox = System.Windows.Controls.ListBox;
using ListBoxItem = System.Windows.Controls.ListBoxItem;
using UserControl = System.Windows.Controls.UserControl;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl : UserControl
{
    private readonly Grid _layout = new();
    private readonly TextBlock _heading = new() { FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _back;
    private readonly Button _home;
    private readonly ThrowingGameWorldControl? _world;
    private readonly FrameworkElement? _worldStage;
    private readonly Border? _nextStage;
    private readonly TextBlock? _status;
    private readonly TextBlock? _imageModelLabel;
    private readonly ComboBox? _imageModel;
    private readonly Button? _save;
    private readonly Button? _open;
    private readonly ListBox? _list;
    private Func<string, string> _localize = key => key;
    private string _statusKey = "ThrowingGames.Project.Saved";
    private bool _saving;

    private ThrowingGamesProjectControl(Action back, Action home, string id, bool compact)
    {
        AutomationProperties.SetAutomationId(this, id);
        AutomationProperties.SetAutomationId(_heading, id + ".Title");
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        if (!compact) _layout.SetResourceReference(MarginProperty, "UiPageMargin");
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _layout.RowDefinitions.Add(new RowDefinition());
        _layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _heading.Margin = new Thickness(0, 0, 0, compact ? 10 : 16);
        _heading.HorizontalAlignment = HorizontalAlignment.Left;
        _heading.VerticalAlignment = VerticalAlignment.Top;
        _heading.SetResourceReference(TextBlock.FontSizeProperty, compact ? "UiSectionFontSize" : "UiPageTitleFontSize");
        _heading.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
        _layout.Children.Add(_heading);

        _back = CreateButton("ThrowingGames.Project.Back", back);
        _back.Margin = new Thickness(0, 0, 12, 0);
        _home = CreateButton("ThrowingGames.Project.Home", home);
        var footer = new WrapPanel
        {
            Margin = new Thickness(0, compact ? 8 : 16, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        if (compact) footer.LayoutTransform = new ScaleTransform(0.7, 0.7);
        footer.Children.Add(_back);
        footer.Children.Add(_home);
        Grid.SetRow(footer, 2);
        _layout.Children.Add(footer);
        Content = _layout;
    }

    internal ThrowingGamesProjectControl(Func<string, string> localize, Action back, Action home,
        IReadOnlyList<ThrowingGameProject> projects, Action<string> openProject)
        : this(back, home, "ThrowingGames.Projects", compact: false)
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AIHub;component/Controls/SettingsResources.xaml", UriKind.Relative)
        });
        _list = new ListBox();
        AutomationProperties.SetAutomationId(_list, "ThrowingGames.Projects.List");
        _list.SetResourceReference(StyleProperty, "SettingsListBoxStyle");
        _list.SetResourceReference(FontSizeProperty, "UiBodyFontSize");
        foreach (var item in projects)
            _list.Items.Add(new ListBoxItem
            {
                Content = $"{item.Title}  ·  {item.CreatedUtc.ToLocalTime():G}",
                Tag = item.Id
            });

        _open = CreateButton("ThrowingGames.Projects.Open", () =>
        {
            if (_list.SelectedItem is ListBoxItem { Tag: string id }) openProject(id);
        }, primary: true);
        _open.IsEnabled = false;
        _list.SelectionChanged += (_, _) => _open.IsEnabled = _list.SelectedItem is not null;
        _open.HorizontalAlignment = HorizontalAlignment.Left;
        _open.Margin = new Thickness(0, 12, 0, 0);
        var chooser = new DockPanel();
        DockPanel.SetDock(_open, Dock.Bottom);
        chooser.Children.Add(_open);
        chooser.Children.Add(_list);
        Grid.SetRow(chooser, 1);
        _layout.Children.Add(chooser);
        Configure(localize);
    }

    internal ThrowingGamesProjectControl(Func<string, string> localize, Action back, Action home,
        ThrowingGameProject project, ThrowingGameProjects store, Func<Window?, string?>? pickImage = null,
        Func<ThrowingGameExpansion>? createExpansion = null, Func<string?>? metadataAuthor = null,
        Func<VisualComponents>? createRefinementComponents = null)
        : this(back, home, "ThrowingGames.Project", compact: true)
    {
        _project = project;
        _store = store;
        if (createExpansion is not null)
            _createExpansion = () =>
            {
                var expansion = createExpansion();
                expansion.ImageModelId = _project!.ImageModelId;
                return expansion;
            };
        _refinementAuthor = metadataAuthor ?? (() => project.Provenance.Author);
        _createRefinementComponents = createRefinementComponents;
        _heading.Text = project.Title;
        _heading.ToolTip = project.Title;
        try
        {
            _savedSource = store.GetWorldImagePath(project);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Throwing game project {0}: saved image unavailable ({1}).", project.Id, error.GetType().Name);
            _statusKey = "ThrowingGames.Project.ImageUnavailable";
        }

        _nextStage = new Border { Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(_nextStage, "ThrowingGames.Project.NextWorkspace");
        _world = new ThrowingGameWorldControl(localize, project.WorldSettings, _savedSource, ShowNext, pickImage, project.WorldImageName);

        _save = CreateButton("ThrowingGames.Project.Save", primary: true);
        _save.HorizontalAlignment = HorizontalAlignment.Left;
        _save.Click += async (_, _) => await SaveWorldAsync();
        _status = new TextBlock { TextWrapping = TextWrapping.Wrap, MaxWidth = 220,
            HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
        AutomationProperties.SetAutomationId(_status, "ThrowingGames.Project.Status");
        _status.SetResourceReference(TextBlock.FontSizeProperty, "UiSmallFontSize");
        _status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _refinementExport = CreateButton("ThrowingGames.Refine.Export");
        _refinementExport.Margin = new Thickness(0, 12, 0, 0);
        _refinementExport.HorizontalAlignment = HorizontalAlignment.Left;
        _refinementExport.Visibility = Visibility.Collapsed;
        _refinementExport.Click += async (_, _) => await ExportRefinedSceneAsync();
        var savePanel = new StackPanel();
        savePanel.Children.Add(_save);
        if (_createExpansion is not null)
        {
            _imageModelLabel = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new(0, 10, 0, 4) };
            _imageModelLabel.SetResourceReference(TextBlock.FontSizeProperty, "UiSmallFontSize");
            _imageModelLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            _imageModel = new ComboBox
            {
                HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 160, MaxWidth = 204,
                ItemsSource = new[] { VisualComponents.Turbo, VisualComponents.Realism }.Select(id => new ComboBoxItem
                {
                    Tag = id, Content = id == VisualComponents.Realism ? "Realism Engine" : "Qwen 2.1 Turbo",
                    ToolTip = ImageGenerationCatalog.DisplayName(id)
                }).ToArray(),
                SelectedValuePath = nameof(ComboBoxItem.Tag), SelectedValue = project.ImageModelId
            };
            AutomationProperties.SetAutomationId(_imageModel, "ThrowingGames.Project.ImageModel");
            _imageModel.SelectionChanged += async (_, _) => await SaveImageModelChoiceAsync();
            savePanel.Children.Add(_imageModelLabel);
            savePanel.Children.Add(_imageModel);
        }
        savePanel.Children.Add(_status);
        savePanel.Children.Add(_refinementExport);
        if (project.ExampleId == ThrowingGameExample.Id) savePanel.Children.Add(CreateResetExampleButton());
        _world.Changed += () =>
        {
            _checkedPendingImage = null;
            ShowStatus("ThrowingGames.Project.Unsaved");
            if (_projectHubUnlocked && _stageIndex < 0)
            {
                UpdateStages();
                RefreshProjectHub();
            }
        };

        _worldStage = new ScrollViewer
        {
            Content = _world,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        var workflow = new Grid();
        workflow.Children.Add(_worldStage);
        workflow.Children.Add(_nextStage);
        _projectOverview = new ContentControl
        {
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Stretch,
            Visibility = Visibility.Collapsed
        };
        workflow.Children.Add(_projectOverview);
        var sidebar = new DockPanel { Margin = new Thickness(0, 0, 12, 10) };
        DockPanel.SetDock(savePanel, Dock.Top);
        sidebar.Children.Add(savePanel);
        sidebar.Children.Add(CreateProjectHub());
        var body = CreateStageLayout(sidebar, workflow);
        Grid.SetRow(body, 1);
        _layout.Children.Add(body);
        Configure(localize);
    }

    internal void Configure(Func<string, string> localize)
    {
        _localize = localize;
        if (_list is not null)
        {
            _heading.Text = localize("ThrowingGames.Project.List");
            AutomationProperties.SetName(_list, _heading.Text);
            _open!.Content = localize("ThrowingGames.Project.Open");
        }
        AutomationProperties.SetName(this, _heading.Text);
        if (_save is not null) _save.Content = localize("ThrowingGames.Project.Save");
        if (_resetExample is not null) _resetExample.Content = localize("ThrowingGames.Project.ResetExample");
        if (_status is not null) _status.Text = localize(_statusKey);
        if (_imageModel is not null)
        {
            _imageModelLabel!.Text = localize("ThrowingGames.Project.ImageModel");
            AutomationProperties.SetName(_imageModel, _imageModelLabel.Text);
            AutomationProperties.SetHelpText(_imageModel, localize("ThrowingGames.Project.ImageModelHint"));
            RefreshImageModelHint();
        }
        _world?.Configure(localize);
        _gameLayout?.Configure(localize);
        _perspectiveEditor?.Configure(localize);
        _refinementEditor?.ConfigureScene();
        _terrain?.Configure(localize);
        ConfigureCollision(localize);
        _sideAssemblyEditor?.Configure(localize);
        foreach (var draft in _calibrationDrafts.Values) draft.Editor.Configure(localize);
        foreach (var draft in _objectZonesDrafts.Values) draft.Editor.Configure(localize);
        _projectileEditor?.Configure(localize);
        _cannonEditor?.Configure(localize);
        _launcherEditor?.Configure(localize);
        _roundTargetEditor?.Configure(localize);
        _partsEditor?.Configure(localize);
        _integratedStand?.Configure(localize);
        _sideStand?.Configure(localize);
        _cameraEditor?.Configure(localize);
        _sideCameraEditor?.Configure(localize);
        ConfigureStepLabels();
        ConfigureProjectHub();
        if (_refinementExport is not null) _refinementExport.Content = localize("ThrowingGames.Refine.Export");
        _back.Content = localize("Literary.Back");
        _home.Content = localize("Literary.Home");
    }

    private async Task SaveImageModelChoiceAsync()
    {
        if (_imageModel?.SelectedValue is not string id || _project is not { } project || id == project.ImageModelId) return;
        if (_restoringStep || IsStageBusy)
        {
            _imageModel.SelectedValue = project.ImageModelId;
            return;
        }
        _saving = true;
        SetBusy(true);
        try
        {
            _project = await Task.Run(() => _store!.SaveImageModel(project, id));
            RefreshImageModelHint();
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game image model {0}: {1}.", project.Id, error.GetType().Name);
            _imageModel.SelectedValue = project.ImageModelId;
            ShowStatus("ThrowingGames.Project.SaveFailed");
        }
        finally
        {
            _saving = false;
            SetBusy(false);
        }
    }

    private void RefreshImageModelHint() => _imageModel!.ToolTip =
        ImageGenerationCatalog.DisplayName(_project!.ImageModelId) + Environment.NewLine + _localize("ThrowingGames.Project.ImageModelHint");

    internal bool TryHandleBack()
    {
        if (_restoringStep || IsStageBusy) return true;
        if (HideProjectOverview()) return true;
        if (_stageIndex < 0) return false;
        if (_stages[_stageIndex] == WorldStage.Audio) _ = NavigateFromProjectHubAsync(_stageIndex - 1);
        else ShowStage(_stageIndex - 1);
        return true;
    }

    private async Task<bool> SaveWorldAsync()
    {
        if (_restoringStep || _saving || _expanding || _perspectiveBusy || IsRefinementBusy || IsTerrainBusy || IsCollisionBusy
            || _sideAssemblyLoading || _calibrationLoading || _objectZonesLoading || _launcherLoading || _roundTargetLoading) return false;
        if (_projectileEditor is { IsInputValid: false })
        {
            ShowStatus("ThrowingGames.Projectile.Invalid");
            return false;
        }
        if (_launcherEditor is { IsInputValid: false })
        {
            ShowStatus(ThrowingGameLauncherControl.Prefix + "Invalid");
            return false;
        }
        if (_partsEditor is { IsInputValid: false })
        {
            ShowStatus("ThrowingGames.Parts.Invalid");
            return false;
        }
        _saving = true;
        SetBusy(true);
        ShowStatus("ThrowingGames.Project.Saving");
        try
        {
            var before = _gameLayout?.ImagePath;
            await PersistWorldAsync();
            await SaveCollisionDraftsAsync();
            await SaveCalibrationDraftAsync();
            await SaveObjectZonesDraftAsync();
            await SaveProjectileDraftAsync();
            await SaveCannonDraftAsync();
            await SaveLauncherDraftAsync();
            await SaveRoundTargetDraftAsync();
            await SavePartsDraftAsync();
            await SaveStandDraftAsync();
            await SaveCameraDraftAsync();
            ShowStatus(_roundTargetDirty ? "ThrowingGames.Project.Unsaved" : "ThrowingGames.Project.WorldSaved");
            if (before is not null && !SameFile(before, _gameLayout?.ImagePath)) AcknowledgeExpansion(before);
            return true;
        }
        catch (OperationCanceledException) when (ApplicationBackgroundOperations.ExitToken.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Throwing game project {0}: save failed ({1}).", _project!.Id, error.GetType().Name);
            ShowStatus(error.Message.StartsWith("ThrowingGames.SideCollision.", StringComparison.Ordinal)
                || error.Message.StartsWith("ThrowingGames.Collision.", StringComparison.Ordinal)
                || error.Message.StartsWith("ThrowingGames.Parts.", StringComparison.Ordinal)
                || error.Message.StartsWith("ThrowingGames.IntegratedStand.", StringComparison.Ordinal)
                || error.Message.StartsWith(ThrowingGameCameraControl.Prefix, StringComparison.Ordinal)
                || error.Message.StartsWith(ThrowingGameCannonControl.Prefix, StringComparison.Ordinal)
                ? error.Message : "ThrowingGames.Project.SaveFailed");
            return false;
        }
        finally
        {
            _saving = false;
            SetBusy(false);
        }
    }

    private void ShowStatus(string key)
    {
        _statusKey = key;
        _status!.Text = _localize(key);
    }

    private Grid CreateStageLayout(FrameworkElement savePanel, FrameworkElement world)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var top = new RowDefinition();
        var bottom = new RowDefinition();
        grid.RowDefinitions.Add(top);
        grid.RowDefinitions.Add(bottom);
        grid.Children.Add(savePanel);
        grid.Children.Add(world);
        SetWideLayout(false);
        grid.SizeChanged += (_, args) =>
        {
            if (args.WidthChanged) SetWideLayout(args.NewSize.Width >= 1100);
        };
        _projectHub!.IsVisibleChanged += (_, _) => SetWideLayout(grid.ActualWidth >= 1100);
        return grid;

        void SetWideLayout(bool wide)
        {
            grid.ColumnDefinitions[0].MinWidth = wide ? 176 : 0;
            grid.ColumnDefinitions[0].Width = wide ? GridLength.Auto : new GridLength(0);
            grid.ColumnDefinitions[2].Width = new GridLength(wide && !_projectHubUnlocked ? 176 : 0);
            savePanel.MaxWidth = wide ? 208 : double.PositiveInfinity;
            _projectHubStepsScroll!.MaxHeight = wide ? double.PositiveInfinity : 128;
            _projectHubActions!.Orientation = wide ? System.Windows.Controls.Orientation.Vertical : System.Windows.Controls.Orientation.Horizontal;
            Grid.SetColumn(savePanel, wide ? 0 : 1);
            Grid.SetColumn(world, 1);
            Grid.SetRow(world, wide ? 0 : 1);
            top.Height = wide ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;
            bottom.Height = wide ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        }
    }

    private static Button CreateButton(string id, Action? clicked = null, bool primary = false)
    {
        var button = new Button();
        button.SetResourceReference(StyleProperty, primary ? "PrimaryButtonStyle" : "SecondaryButtonStyle");
        AutomationProperties.SetAutomationId(button, id);
        if (clicked is not null) button.Click += (_, _) => clicked();
        return button;
    }
}
