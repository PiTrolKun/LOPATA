using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.ThrowingGames;
using MessageBox = System.Windows.MessageBox;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ThrowingGameTerrainWork? _terrainWork;
    private ThrowingGameTerrainControl? _terrain;
    private ThrowingGameTerrainResult? _reviewedTerrain;
    private (ThrowingGameTerrainResult Terrain, ThrowingGameCollisionHeightmap Map)? _preparedTopTerrain;
    private Task _loadTerrain = Task.CompletedTask;
    private bool _terrainLoading;
    private bool _terrainRunning;

    private bool IsTerrainBusy => _terrainLoading || _terrainRunning;
    private ThrowingGameTerrainWork TerrainWork => _terrainWork ??= new();

    private sealed record TerrainInput(string ProjectId, string Path, ThrowingGameLayout Layout, ThrowingGameTerrainCamera Camera)
    {
        internal bool Matches(ThrowingGameTerrainResult result) => result.ProjectId == ProjectId &&
            SameFile(result.SourcePath, Path) && result.Layout == Layout && result.Camera == Camera;
    }

    private async Task LoadTerrainAsync(ThrowingGameTerrainControl target)
    {
        _terrainLoading = true;
        UpdateRefinementControls();
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var input = await ReadTerrainInputAsync(token);
            await LoadTerrainSourceAsync(target, input, token);
            var result = _reviewedTerrain is { } current && input.Matches(current) ? current
                : await TerrainWork.FindLatestAsync(input.ProjectId, input.Path, input.Layout, input.Camera, token);
            if (result is not null) await ShowTerrainResultAsync(target, result, token);
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game terrain open {0}: {1}.", ProjectId, error.GetType().Name);
            target.ShowStatus("OpenFailed");
        }
        finally
        {
            _terrainLoading = false;
            UpdateRefinementControls();
        }
    }

    private async Task RunTerrainAsync(ThrowingGameTerrainScale? scale)
    {
        if (!CanAdvanceStage || _terrain is not { } target) return;
        var token = ApplicationBackgroundOperations.ExitToken;
        _terrainRunning = true;
        UpdateRefinementControls();
        try
        {
            target.ShowStatus("Preparing");
            if (!await TerrainWork.PrepareAsync(false, token))
            {
                target.ShowStatus("DownloadRequired");
                if (Window.GetWindow(this) is not { } owner ||
                    MessageBox.Show(owner, _localize("ThrowingGames.Terrain.DownloadQuestion"),
                        _localize("ThrowingGames.Terrain.Title"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
                var preparing = true;
                var progress = new Progress<ManagedModelDownloadProgress>(item =>
                {
                    if (preparing && item.TotalBytes > 0)
                        target.ShowStatus("Downloading", (int)Math.Clamp(100d * item.DownloadedBytes / item.TotalBytes, 0, 100));
                });
                try
                {
                    if (!await TerrainWork.PrepareAsync(true, progress, token))
                    {
                        target.ShowStatus("DownloadRequired");
                        return;
                    }
                }
                finally { preparing = false; }
            }

            // The operation can be resumed only from the committed game layout and accepted image version.
            await PersistWorldAsync();
            ShowStatus("ThrowingGames.Project.WorldSaved");
            var input = await ReadTerrainInputAsync(token);
            await LoadTerrainSourceAsync(target, input, token);
            target.ShowStatus("Analyzing");
            var result = await TerrainWork.GenerateAsync(input.ProjectId, input.Path, input.Layout, input.Camera, scale, token,
                _localize("ThrowingGames.Terrain.Title"));
            await ShowTerrainResultAsync(target, result, token);
            if (result.OperationId is { } id && IsVisible && Window.GetWindow(this) is { IsVisible: true })
                ApplicationBackgroundOperations.Current?.Acknowledge(id);
        }
        catch (OperationCanceledException)
        {
            target.ShowStatus("Canceled");
        }
        catch (BackgroundOperationWaitingException error)
        {
            ShowTerrainError(target, error, "Waiting");
        }
        catch (Exception error)
        {
            ComponentAuditFailures.Report(error);
            Trace.TraceWarning("Throwing game terrain {0}: {1}.", ProjectId, error.GetType().Name);
            ShowTerrainError(target, error, "Failed");
        }
        finally
        {
            _terrainRunning = false;
            UpdateRefinementControls();
        }
    }

    internal async Task<bool> ViewTerrainAsync(ThrowingGameTerrainResult result)
    {
        if (_saving || _expanding || _perspectiveBusy || IsRefinementBusy || _terrainRunning || result.ProjectId != ProjectId)
            return false;

        var token = ApplicationBackgroundOperations.ExitToken;
        try
        {
            await _loadTerrain;
            var input = await ReadTerrainInputAsync(token);
            if (!input.Matches(result) || !OpenStage(WorldStage.Terrain)) return false;
            await _loadTerrain;
            if (_terrain is not { } target) return false;
            await ShowTerrainResultAsync(target, result, token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game terrain result {0}: {1}.", ProjectId, error.GetType().Name);
            _terrain?.ShowStatus("OpenFailed");
            return false;
        }
    }

    private Task<TerrainInput> ReadTerrainInputAsync(CancellationToken token)
    {
        var project = _project!;
        var store = _store!;
        var settings = _world!.Settings;
        var basis = CurrentBasis;
        var source = CurrentRefinementBasis();
        var savedSource = SameFile(CurrentSource, _savedSource);
        var layout = SameFile(basis, _layoutSource) && _layoutWithExpansion == settings.ExpandWorld && _gameLayout is not null
            ? _gameLayout.Layout : savedSource ? project.WorldLayout : new ThrowingGameLayout();
        var view = settings.Perspective ?? throw new InvalidDataException("ThrowingGames.Terrain.OpenFailed");
        return Task.Run(() =>
        {
            var camera = new ThrowingGameTerrainCamera(view, view == ThrowingGamePerspective.Top ? 90 : null);
            if (savedSource && ThrowingGameProjects.ActivePerspective(project) is { } active && active != ThrowingGameProjects.OriginalPerspective)
            {
                var variant = ThrowingGameProjects.PerspectiveVariants(project).Single(item => item.Id == active);
                var elevation = view == ThrowingGamePerspective.Top ? 90 - variant.Tilt.Degrees : variant.Tilt.Degrees;
                camera = new(view, elevation, variant.FromAi, variant.Tilt.Horizontal, variant.Tilt.Vertical);
            }

            if (settings.RefineWithAi && store.FindSceneRefinement(project, source) is { CurrentVersion: { } version } scene)
                source = new ProfessionalImageStore(scene.RootFolder).GetAssetPath(scene, version);
            return new TerrainInput(project.Id, source, layout, camera);
        }, token);
    }

    private static async Task LoadTerrainSourceAsync(ThrowingGameTerrainControl target, TerrainInput input, CancellationToken token)
    {
        var preview = await Task.Run(() => ThrowingGamePerspectiveRaster.ReadImage(input.Path, 1600), token);
        target.SetSource(preview, input.Layout);
    }

    private async Task ShowTerrainResultAsync(ThrowingGameTerrainControl target, ThrowingGameTerrainResult result,
        CancellationToken token)
    {
        var overhead = result.Camera.View == ThrowingGamePerspective.Top && File.Exists(ThrowingGameCollisionMesh.ArchivePath(result));
        var settings = overhead ? await ReadTerrainCollisionSettingsAsync(result, token) : null;
        var known = _preparedTopTerrain is { } saved && saved.Terrain == result ? saved.Map : null;
        var maps = await Task.Run(() =>
        {
            var height = ThrowingGamePerspectiveRaster.ReadImage(result.HeightPath, 1800);
            var distance = ThrowingGamePerspectiveRaster.ReadImage(result.DistancePath, 1800);
            ThrowingGameCollisionHeightmap? map = null;
            ThrowingGameTerrainSummary? probe = null;
            if (settings is not null)
            {
                map = known ?? ThrowingGameCollisionMesh.Read(result, token);
                height = ThrowingGameCollisionHeightOverlay.Apply(height, map, token);
                if (result.Summary.Outcomes.Length > 0)
                    probe = ThrowingGameCollisionProbe.FromMesh(result, map.Build(settings, token), token);
            }
            return (height, distance, map, probe);
        }, token);
        _preparedTopTerrain = maps.map is not null ? (result, maps.map) : null;
        target.SetResult(result, maps.height, maps.distance, maps.probe);
        _reviewedTerrain = result;
    }

    private async Task<ThrowingGameTopCollisionSettings> ReadTerrainCollisionSettingsAsync(ThrowingGameTerrainResult result,
        CancellationToken token)
    {
        var draft = _collisionDrafts.Values.FirstOrDefault(item => item.Terrain == result);
        if (draft?.Editor is ThrowingGameTopCollisionControl editor) return editor.Settings;
        try
        {
            var scene = await _store!.GetCollisionSceneAsync(_project!, token);
            if (SameFile(scene.SourcePath, result.SourcePath) && scene.Layout == result.Layout && scene.Camera == result.Camera)
                return await _store.LoadTopCollisionAsync(scene, result, token) ?? new();
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game terrain surface settings {0}: {1}.", ProjectId, error.GetType().Name);
        }
        return new();
    }

    private static bool IsTerrainReadError(Exception error) => error is IOException or InvalidDataException or JsonException
        or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or InvalidOperationException;

    private static void ShowTerrainError(ThrowingGameTerrainControl control, Exception error, string fallback)
    {
        const string prefix = "ThrowingGames.Terrain.";
        control.ShowStatus(error.Message.StartsWith(prefix, StringComparison.Ordinal) ? error.Message[prefix.Length..] : fallback);
    }
}
