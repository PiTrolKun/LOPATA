using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using MessageBox = System.Windows.MessageBox;
using Panel = System.Windows.Controls.Panel;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private enum WorldStage { Perspective, Layout, Refine, Terrain, Collision, SideAssembly, Calibration, ObjectZones, Stand, Projectile, Launcher, RoundTarget, Parts, IntegratedStand, Camera, Cannon, Audio, StartScreen, Export }

    private ThrowingGameProject? _project;
    private ThrowingGameProjects? _store;
    private Func<ThrowingGameExpansion>? _createExpansion;
    private string? _savedSource;
    private string? _layoutSource;
    private ThrowingGameLayoutControl? _gameLayout;
    private bool _layoutWithExpansion;
    private bool _expanding;
    private WorldStage[] _stages = [];
    private int _stageIndex = -1;
    private TextBlock? _stepTitle;
    private Button? _stepNext;
    private string? _checkedPendingImage;
    private string? _resolvedPendingImage;

    private string? CurrentSource
    {
        get
        {
            if (_world?.PendingImagePath is not { } pending) return _savedSource;
            if (SameFile(pending, _checkedPendingImage)) return _resolvedPendingImage;
            _checkedPendingImage = _resolvedPendingImage = pending;
            if (_savedSource is not null)
            {
                try
                {
                    using var file = File.OpenRead(pending);
                    if (string.Equals(Convert.ToHexString(SHA256.HashData(file)), Path.GetFileNameWithoutExtension(_savedSource),
                        StringComparison.OrdinalIgnoreCase))
                        _resolvedPendingImage = _savedSource;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { Trace.TraceWarning("Throwing game source comparison: {0}.", error.GetType().Name); }
            }
            return _resolvedPendingImage;
        }
    }
    private string? CurrentBasis => SameFile(CurrentSource, _savedSource)
        ? _store!.GetWorldBasisPath(_project!) : CurrentSource;

    private void ShowNext()
    {
        UpdateStages();
        ShowStage(0);
    }

    private void UpdateStages()
    {
        var settings = _world!.Settings;
        List<WorldStage> stages = [];
        if (settings.CorrectPerspective) stages.Add(WorldStage.Perspective);
        stages.Add(WorldStage.Layout);
        if (settings.RefineWithAi) stages.Add(WorldStage.Refine);
        stages.Add(WorldStage.Terrain);
        stages.Add(WorldStage.Collision);
        if (settings.Perspective == ThrowingGamePerspective.Side) stages.Add(WorldStage.SideAssembly);
        else stages.Add(WorldStage.Calibration);
        stages.Add(WorldStage.ObjectZones);
        stages.Add(WorldStage.Stand);
        stages.Add(WorldStage.Projectile);
        if (settings.Perspective == ThrowingGamePerspective.Top)
        {
            stages.Add(WorldStage.Launcher);
            stages.Add(WorldStage.RoundTarget);
            stages.Add(WorldStage.Parts);
            stages.Add(WorldStage.IntegratedStand);
            stages.Add(WorldStage.Camera);
        }
        else if (settings.Perspective == ThrowingGamePerspective.Side)
        {
            stages.Add(WorldStage.Cannon);
            stages.Add(WorldStage.RoundTarget);
            stages.Add(WorldStage.Parts);
            stages.Add(WorldStage.IntegratedStand);
            stages.Add(WorldStage.Camera);
        }
        if (settings.Perspective.HasValue) stages.AddRange([WorldStage.Audio, WorldStage.StartScreen, WorldStage.Export]);
        _stages = stages.ToArray();
    }

    private bool OpenStage(WorldStage stage)
    {
        if (_restoringStep) return false;
        if (_stageIndex >= 0 && _stages[_stageIndex] == stage) return true;
        if (!CanAdvanceStage || stage == WorldStage.Stand
            && _objectZonesHost?.Content is not ThrowingGameObjectZonesControl { CanAdvance: true }) return false;
        UpdateStages();
        var index = Array.IndexOf(_stages, stage);
        if (index < 0) return false;
        ShowStage(index);
        return _stageIndex == index;
    }

    private void ShowStage(int index)
    {
        HideProjectOverview();
        _stageLoad = Task.CompletedTask;
        _stepNext = null;
        _stepTitle = null;
        _startScreenEditor = null;
        _exportEditor = null;
        _collisionHost = null;
        _sideAssemblyHost = null;
        _sideAssemblyEditor = null;
        _calibrationHost = null;
        _objectZonesHost = null;
        _launcherHost = null;
        _launcherLoading = false;
        _roundTargetHost = null;
        _roundTargetLoading = false;
        if (index == -1)
        {
            _stageIndex = -1;
            _terrain = null;
            _nextStage!.Child = null;
            _nextStage.Visibility = Visibility.Collapsed;
            _worldStage!.Visibility = Visibility.Visible;
            UpdateRefinementControls();
            RememberEditorStep();
            return;
        }

        var stage = _stages[index];
        var container = new DockPanel();
        ContentControl? refinementHost = null;
        ContentControl? collisionHost = null;
        ContentControl? assemblyHost = null;
        ContentControl? calibrationHost = null;
        ContentControl? objectZonesHost = null;
        ContentControl? launcherHost = null;
        ContentControl? roundTargetHost = null;
        ThrowingGameTerrainControl? terrain = null;
        if (index + 1 < _stages.Length)
        {
            _stepNext = CreateButton("ThrowingGames.Project.StageNext", () =>
            {
                if (!_restoringStep && CanContinueToNextStage) ShowStage(index + 1);
            }, primary: true);
            _stepNext.Margin = new Thickness(0, 12, 0, 0);
            _stepNext.HorizontalAlignment = stage is WorldStage.Audio or WorldStage.StartScreen
                ? HorizontalAlignment.Right : HorizontalAlignment.Center;
            DockPanel.SetDock(_stepNext, Dock.Bottom);
            container.Children.Add(_stepNext);
        }
        if (stage is WorldStage.Layout or WorldStage.Perspective)
        {
            try
            {
                if (stage == WorldStage.Layout) EnsureGameLayout();
                else EnsurePerspectiveEditor();
                var editor = stage == WorldStage.Layout ? (FrameworkElement)_gameLayout! : _perspectiveEditor!;
                if (editor.Parent is Panel previous) previous.Children.Remove(editor);
                container.Children.Add(editor);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException
                or UnauthorizedAccessException or NotSupportedException or FormatException)
            {
                Trace.TraceWarning("Throwing game layout: {0}.", error.GetType().Name);
                ShowStatus("ThrowingGames.Layout.ImageError");
                return;
            }
        }
        else if (stage == WorldStage.Refine)
        {
            _stepTitle = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            _stepTitle.SetResourceReference(TextBlock.FontSizeProperty, "UiSectionFontSize");
            _stepTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");
            _stepTitle.Margin = new Thickness(14, 0, 14, 10);
            DockPanel.SetDock(_stepTitle, Dock.Top);
            container.Children.Add(_stepTitle);
            refinementHost = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            container.Children.Add(refinementHost);
        }
        else if (stage == WorldStage.Terrain)
        {
            terrain = new ThrowingGameTerrainControl(_localize, RunTerrainAsync);
            container.Children.Add(terrain);
        }
        else if (stage == WorldStage.Projectile)
        {
            AttachProjectileEditor(container);
        }
        else if (stage == WorldStage.Cannon)
        {
            AttachCannonEditor(container);
        }
        else if (stage == WorldStage.Parts)
        {
            AttachPartEditor(container);
        }
        else if (stage == WorldStage.IntegratedStand)
        {
            var fromCamera = ActiveCamera?.Parent is Panel cameraHost && ReferenceEquals(cameraHost, _nextStage!.Child);
            AttachIntegratedStand(container, fromCamera);
        }
        else if (stage == WorldStage.Camera)
        {
            AttachThrowCamera(container);
        }
        else if (stage == WorldStage.Audio)
        {
            container.Children.Add(CreateAudioWorkspace());
            _projectHubUnlocked = true;
        }
        else if (stage == WorldStage.StartScreen)
        {
            _startScreenEditor = new ThrowingGameStartEditor(_localize, _store!, _project!);
            container.Children.Add(_startScreenEditor);
            _projectHubUnlocked = true;
        }
        else if (stage == WorldStage.Export)
        {
            _exportEditor = new ThrowingGameExportControl(_store!, _project!, _localize, HasPendingCollisionSceneChanges,
                () => LocalizationService.ForCurrentInterface().CurrentLanguageCode);
            _exportEditor.BusyChanged += UpdateRefinementControls;
            container.Children.Add(_exportEditor);
            _projectHubUnlocked = true;
        }
        else if (stage is WorldStage.Collision or WorldStage.SideAssembly or WorldStage.Calibration or WorldStage.ObjectZones or WorldStage.Launcher
            or WorldStage.Stand or WorldStage.RoundTarget)
        {
            var host = new ContentControl
            {
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            if (stage == WorldStage.Collision)
            {
                collisionHost = host;
                AutomationProperties.SetAutomationId(host, "ThrowingGames.Collision.Workspace");
            }
            else if (stage == WorldStage.SideAssembly) assemblyHost = host;
            else if (stage == WorldStage.ObjectZones) objectZonesHost = host;
            else if (stage == WorldStage.Launcher) launcherHost = host;
            else if (stage == WorldStage.RoundTarget) roundTargetHost = host;
            else calibrationHost = host;
            container.Children.Add(host);
        }

        _stageIndex = index;
        _terrain = terrain;
        _nextStage!.Child = container;
        _worldStage!.Visibility = Visibility.Collapsed;
        _nextStage.Visibility = Visibility.Visible;
        ConfigureStepLabels();
        if (refinementHost is not null) _stageLoad = _loadRefinement = LoadRefinementAsync(refinementHost);
        if (terrain is not null) _stageLoad = _loadTerrain = LoadTerrainAsync(terrain);
        if (collisionHost is not null)
        {
            _collisionHost = collisionHost;
            _stageLoad = LoadCollisionAsync(collisionHost);
        }
        if (assemblyHost is not null)
        {
            _sideAssemblyHost = assemblyHost;
            _stageLoad = LoadSideAssemblyAsync(assemblyHost);
        }
        if (calibrationHost is not null)
        {
            _calibrationHost = calibrationHost;
            _stageLoad = LoadCalibrationStageAsync(calibrationHost, stand: stage == WorldStage.Stand);
        }
        if (objectZonesHost is not null)
        {
            _objectZonesHost = objectZonesHost;
            _stageLoad = LoadObjectZonesStageAsync(objectZonesHost);
        }
        if (launcherHost is not null)
        {
            _launcherHost = launcherHost;
            _stageLoad = LoadLauncherStageAsync(launcherHost);
        }
        if (roundTargetHost is not null)
        {
            _roundTargetHost = roundTargetHost;
            _stageLoad = LoadRoundTargetStageAsync(roundTargetHost);
        }
        UpdateRefinementControls();
        RememberEditorStep();
    }

    private void ConfigureStepLabels()
    {
        if (_stepNext is not null)
            _stepNext.Content = _localize(_stageIndex >= 0 ? _stages[_stageIndex] switch
            {
                WorldStage.Camera => ProjectHubPrefix + "Audio",
                WorldStage.Parts => "ThrowingGames.IntegratedStand.Open",
                WorldStage.IntegratedStand => ThrowingGameCameraControl.Prefix + "Open",
                WorldStage.Projectile when _world?.Settings.Perspective == ThrowingGamePerspective.Side => ThrowingGameCannonControl.Prefix + "Open",
                WorldStage.Cannon => ThrowingGameRoundTargetControl.Prefix + "Title",
                WorldStage.RoundTarget when _world?.Settings.Perspective == ThrowingGamePerspective.Side => "ThrowingGames.Parts.Title",
                _ => "ThrowingGames.World.Next"
            } : "ThrowingGames.World.Next");
        if (_stepTitle is not null) _stepTitle.Text = _localize("ThrowingGames.World.RefineWithAi");
    }

    private void EnsureGameLayout()
    {
        var source = CurrentBasis ?? throw new InvalidDataException("ThrowingGames.Layout.ImageError");
        var expand = _world!.Settings.ExpandWorld;
        if (_gameLayout is not null && SameFile(source, _layoutSource) && expand == _layoutWithExpansion) return;

        var savedBasis = SameFile(CurrentSource, _savedSource);
        var reuseLayout = savedBasis && expand == _project!.WorldSettings.ExpandWorld;
        var expanded = expand && savedBasis ? _store!.GetExpandedWorldImagePath(_project!) : null;
        var initialImage = expanded ?? source;
        var layout = reuseLayout ? _project!.WorldLayout : new ThrowingGameLayout();
        _gameLayout = new ThrowingGameLayoutControl(_localize, initialImage, layout, expand,
            (direction, percent, wishes) => _ = RunExpansionAsync(direction, percent, wishes));
        _layoutSource = source;
        _layoutWithExpansion = expand;
        _gameLayout.Changed += () => ShowStatus("ThrowingGames.Project.Unsaved");
        _gameLayout.HistoryImageUnavailable += () => ShowStatus("ThrowingGames.Layout.ImageError");
    }

    private async Task PersistWorldAsync(ThrowingGamePerspectiveChange? perspective = null)
    {
        var oldBasis = CurrentBasis;
        var settings = _world!.Settings;
        var pickedImage = SameFile(CurrentSource, _savedSource) ? null : _world.PendingImagePath;
        var hasLayout = SameFile(oldBasis, _layoutSource) && _layoutWithExpansion == settings.ExpandWorld;
        var layout = hasLayout ? _gameLayout?.Layout : null;
        var selectedImage = hasLayout && settings.ExpandWorld ? _gameLayout?.ImagePath : null;
        var useOriginal = SameFile(selectedImage, oldBasis);
        var expanded = !useOriginal && selectedImage is not null && !SameFile(selectedImage, _store!.GetExpandedWorldImagePath(_project!))
            ? selectedImage : null;
        var previousPerspective = ThrowingGameProjects.ActivePerspective(_project!);
        var saved = await Task.Run(() => _store!.SaveWorld(_project!, settings, pickedImage, layout, expanded, useOriginal, perspective));
        var switched = perspective is not null && previousPerspective != ThrowingGameProjects.ActivePerspective(saved);
        _project = saved;
        if (pickedImage is not null)
        {
            _savedSource = _store!.GetWorldImagePath(saved);
            if (SameFile(_perspectiveSource, pickedImage)) _perspectiveSource = _savedSource;
            if (hasLayout && !switched && _savedSource is not null)
            {
                _layoutSource = _savedSource;
                _gameLayout!.RebaseHistoryImage(pickedImage, _savedSource);
            }
        }
        if (expanded is not null && !switched && _store!.GetExpandedWorldImagePath(saved) is { } managedExpansion)
            _gameLayout!.RebaseHistoryImage(expanded, managedExpansion);
        if (switched)
        {
            _gameLayout = null;
            _layoutSource = null;
        }
        _world.MarkSaved();
    }

    private void SetBusy(bool busy)
    {
        _world!.SetBusy(busy);
        _gameLayout?.SetBusy(busy);
        _perspectiveEditor?.SetBusy(busy);
        if (_refinementEditor is not null) _refinementEditor.IsEnabled = !busy;
        if (_roundTargetEditor is not null) _roundTargetEditor.IsEnabled = !busy;
        if (_partsEditor is not null) _partsEditor.IsEnabled = !busy;
        if (_integratedStand is not null) _integratedStand.IsEnabled = !busy;
        if (_sideStand is not null) _sideStand.IsEnabled = !busy;
        if (_cameraEditor is not null) _cameraEditor.IsEnabled = !busy;
        if (_sideCameraEditor is not null) _sideCameraEditor.IsEnabled = !busy;
        UpdateRefinementControls();
        UpdateStageNext();
    }

    private bool IsStageBusy => _resettingExample || _saving || _expanding || _perspectiveBusy || IsRefinementBusy || IsTerrainBusy
        || IsCollisionBusy || _sideAssemblyLoading || _calibrationLoading || _objectZonesLoading || _launcherLoading || _roundTargetLoading
        || _audioWorkspace?.MusicBusy == true || _exportEditor?.IsBusy == true;

    private bool CanAdvanceStage => !IsStageBusy
        && !(_collisionHost?.Content is ThrowingGameSideCollisionControl { HasValidSettings: false })
        && !(_stageIndex >= 0 && _stages[_stageIndex] == WorldStage.Perspective && _perspectiveEditor?.RequiresAcceptedAi == true);

    private bool CanContinueToNextStage => CanAdvanceStage && (_stageIndex < 0 || _stages[_stageIndex] switch
    {
        WorldStage.SideAssembly => _sideAssembly?.Assembly.Ground is { IsValid: true },
        WorldStage.Calibration => _calibrationHost?.Content is ThrowingGameCalibrationControl { HasTopSurface: true },
        WorldStage.ObjectZones => _objectZonesHost?.Content is ThrowingGameObjectZonesControl { CanAdvance: true },
        WorldStage.Stand => _calibrationHost?.Content is ThrowingGameCalibrationControl,
        WorldStage.Projectile => _projectileEditor is { IsInputValid: true },
        WorldStage.Launcher => _launcherStageContext is not null && _launcherEditor is { IsInputValid: true },
        WorldStage.Cannon => _cannonStageContext is not null && _cannonEditor is not null,
        WorldStage.Parts => _partsEditor is { IsInputValid: true },
        WorldStage.IntegratedStand => ActiveStand is { IsInputValid: true, Parent: Panel host }
            && ReferenceEquals(host, _nextStage?.Child),
        _ => true
    });

    private void UpdateStageNext()
    {
        RefreshProjectHub();
        if (_stepNext is null) return;
        _stepNext.IsEnabled = !_restoringStep && CanContinueToNextStage;
        _stepNext.Opacity = _stepNext.IsEnabled ? 1 : .5;
    }

    private async Task RunExpansionAsync(ThrowingGameExpansionDirection direction, int percent, string? wishes)
    {
        if (_expanding || _saving || _perspectiveBusy || _gameLayout is null || _createExpansion is null) return;
        var currentLayout = _gameLayout;
        var token = ApplicationBackgroundOperations.ExitToken;
        var acceptingPreview = true;
        var preview = new Progress<ThrowingGameExpansionPreview>(frame =>
        {
            if (acceptingPreview) currentLayout.ShowExpansionPreview(frame);
        });
        _expanding = true;
        SetBusy(true);
        try
        {
            var original = CurrentBasis ?? throw new InvalidDataException("ThrowingGames.Layout.ImageError");
            currentLayout.BeginExpansionPreview(original, direction, percent);
            ShowStatus("ThrowingGames.Layout.Preparing");
            var expansion = _createExpansion();
            if (!await expansion.PrepareAsync(false, token))
            {
                ShowStatus("ThrowingGames.Layout.DownloadRequired");
                if (Window.GetWindow(this) is not { } owner ||
                    MessageBox.Show(owner, _localize("ThrowingGames.Layout.DownloadQuestion"),
                        _localize("ThrowingGames.Layout.ExpansionTitle"), MessageBoxButton.YesNo, MessageBoxImage.Question)
                    != MessageBoxResult.Yes) return;
                ShowStatus("ThrowingGames.Layout.Downloading");
                if (!await expansion.PrepareAsync(true, token))
                {
                    ShowStatus("ThrowingGames.Layout.DownloadRequired");
                    return;
                }
            }

            // Both references must already be in managed project storage before creating a resumable job.
            await PersistWorldAsync();
            var source = CurrentBasis ?? throw new InvalidDataException("ThrowingGames.Layout.ImageError");
            var world = _store!.GetExpandedWorldImagePath(_project!) ?? source;
            ShowStatus("ThrowingGames.Layout.Generating");
            var output = await expansion.ExpandAsync(_project!.Id, source, world, direction, percent, token, preview, wishes);
            acceptingPreview = false;
            currentLayout.EndExpansionPreview();
            currentLayout.ApplyExpansion(output, direction);
            await PersistWorldAsync();
            ShowStatus("ThrowingGames.Project.WorldSaved");
            AcknowledgeExpansion(output);
        }
        catch (OperationCanceledException)
        {
            ShowStatus("ThrowingGames.Layout.Canceled");
        }
        catch (Exception error)
        {
            ComponentAuditFailures.Report(error);
            Trace.TraceWarning("Throwing game expansion {0}: {1}.", _project?.Id, error.GetType().Name);
            ShowStatus(error.Message.StartsWith("ThrowingGames.", StringComparison.Ordinal) ||
                error.Message.StartsWith("Generation.", StringComparison.Ordinal)
                ? error.Message
                : "ThrowingGames.Layout.GenerationFailed");
        }
        finally
        {
            acceptingPreview = false;
            currentLayout.EndExpansionPreview();
            _expanding = false;
            SetBusy(false);
        }
    }

    internal string? ProjectId => _project?.Id;

    internal async Task<bool> ViewExpansionAsync(ThrowingGameExpansionResult result)
    {
        if (_expanding || _saving || _perspectiveBusy || result.ProjectId != ProjectId ||
            !SameFile(result.SourcePath, CurrentBasis) || !_world!.Settings.ExpandWorld) return false;
        var savedBase = _store!.GetExpandedWorldImagePath(_project!) ?? CurrentBasis;
        if (!SameFile(result.WorldPath, savedBase)) return false;

        if (!OpenStage(WorldStage.Layout) || _gameLayout is null || !SameFile(result.WorldPath, _gameLayout.ImagePath)) return false;
        _gameLayout.ApplyExpansion(result.Path, result.Direction);
        return await SaveWorldAsync();
    }

    private void AcknowledgeExpansion(string output)
    {
        var operations = ApplicationBackgroundOperations.Current;
        var notice = operations?.State?.Notices.LastOrDefault(item =>
            item.Kind == ThrowingGameExpansion.BackgroundKind && item.Project == ProjectId);
        if (notice is null || operations?.LoadResult(notice.Id) is not { } state ||
            ThrowingGameExpansion.TryGetResult(state) is not { } result || !SameFile(result.Path, output)) return;
        operations.Acknowledge(notice.Id);
    }

    private static bool SameFile(string? first, string? second) =>
        first is not null && string.Equals(first, second, StringComparison.OrdinalIgnoreCase);
}
