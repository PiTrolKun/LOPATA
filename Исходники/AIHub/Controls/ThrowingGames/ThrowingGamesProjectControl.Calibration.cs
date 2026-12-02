using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private readonly Dictionary<ThrowingGameCollisionScene, CalibrationDraft> _calibrationDrafts = [];
    private (ThrowingGameCollisionScene Scene, CollisionDraft Draft)? _calibrationCollision;
    private ContentControl? _calibrationHost;
    private bool _calibrationLoading;

    private sealed class CalibrationDraft(ThrowingGameCalibrationControl editor, ThrowingGameCalibrationPose? saved, BitmapSource frame)
    {
        public ThrowingGameCalibrationControl Editor { get; } = editor;
        public ThrowingGameCalibrationPose? Saved { get; set; } = saved;
        public BitmapSource Frame { get; } = frame;
        public ThrowingGameCalibrationTrialSurface? Surface { get; set; }
        public bool Dirty => Editor.Pose != Saved;
    }

    private async Task LoadCalibrationStageAsync(ContentControl host, bool stand)
    {
        _calibrationLoading = true;
        UpdateRefinementControls();
        var status = new TextBlock { Text = _localize("ThrowingGames.Calibration.Loading"), TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(status, "ThrowingGames.Calibration.Status");
        host.Content = status;
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var scene = await _store!.GetCollisionSceneAsync(_project!, token);
            if (!_calibrationDrafts.TryGetValue(scene, out var draft))
            {
                var saved = await _store.LoadCalibrationAsync(scene, token);
                var frame = await Task.Run(() => ThrowingGamePerspectiveRaster.CropGameFrame(
                    ThrowingGamePerspectiveRaster.ReadImage(scene.SourcePath, 2048), scene.Layout), token);
                var editor = new ThrowingGameCalibrationControl(_localize, frame, scene.Camera, saved ?? new(),
                    _ => ShowStatus("ThrowingGames.Project.Unsaved"));
                draft = new(editor, saved, frame);
                _calibrationDrafts.Add(scene, draft);
            }
            await LoadCalibrationSurfaceAsync(scene, draft, token);
            draft.Editor.SetProjectStandStage(stand);
            if (draft.Editor.Parent is ContentControl previous) previous.Content = null;
            host.Content = draft.Editor;
            if (draft.Dirty) ShowStatus("ThrowingGames.Project.Unsaved");
        }
        catch (OperationCanceledException)
        {
            status.Text = _localize("ThrowingGames.Calibration.Canceled");
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game calibration {0}: {1}.", ProjectId, error.GetType().Name);
            status.Text = _localize("ThrowingGames.Calibration.OpenFailed");
        }
        finally
        {
            _calibrationLoading = false;
            UpdateRefinementControls();
        }
    }

    private async Task LoadCalibrationSurfaceAsync(ThrowingGameCollisionScene scene, CalibrationDraft draft,
        CancellationToken token)
    {
        ThrowingGameCalibrationTrialSurface? surface = null;
        ThrowingGameSideObjectPlacement? placement = null;
        try
        {
            if (_calibrationCollision is { } prior && prior.Scene == scene)
            {
                if (prior.Draft.Editor is ThrowingGameTopCollisionControl top
                    && await top.GetCalibrationMeshAsync(token) is { TriangleCount: > 0 } mesh)
                {
                    surface = ThrowingGameCalibrationTrialSurface.Top(mesh, prior.Draft.Terrain?.Summary.Metric == true);
                }
                else if (prior.Draft.Editor is ThrowingGameSideCollisionControl side)
                {
                    var data = side.GetSnapshot();
                    placement = data.Settings.Placement;
                    var spanX = 1d;
                    var spanY = (double)draft.Frame.PixelHeight / draft.Frame.PixelWidth;
                    var metric = false;
                    var assemblyForScene = _sideAssembly is { } current && current.Scene == scene ? _sideAssembly : null;
                    var terrain = assemblyForScene is { } existing ? existing.Terrain : await FindSideTerrainAsync(scene, token);
                    if (terrain is { Summary.Metric: true, Scale: { } scale })
                    {
                        var summary = terrain.Summary;
                        var dx = (scale.X2 - scale.X1) * summary.SourceWidth;
                        var dy = (scale.Y2 - scale.Y1) * summary.SourceHeight;
                        var unitsPerPixel = scale.Meters / Math.Sqrt(dx * dx + dy * dy);
                        var width = summary.Crop[2] * unitsPerPixel;
                        var height = summary.Crop[3] * unitsPerPixel;
                        metric = double.IsFinite(width) && double.IsFinite(height) && width > 0 && height > 0;
                        if (metric) (spanX, spanY) = (width, height);
                    }
                    surface = await Task.Run(() =>
                    {
                        var assembly = assemblyForScene?.Assembly ?? ThrowingGameSideSceneAssembly.Build(data, terrain, token);
                        return ThrowingGameCalibrationTrialSurface.Side(assembly.Data, spanX, spanY, metric, assembly);
                    }, token);
                }
            }
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game calibration surface {0}: {1}.", ProjectId, error.GetType().Name);
        }
        draft.Surface = surface;
        draft.Editor.SetTrialSurface(surface, scene.Layout, placement);
    }

    private async Task SaveCalibrationDraftAsync()
    {
        if (!_calibrationDrafts.Values.Any(draft => draft.Dirty)) return;
        var token = ApplicationBackgroundOperations.ExitToken;
        var scene = await _store!.GetCollisionSceneAsync(_project!, token);
        if (!_calibrationDrafts.TryGetValue(scene, out var draft) || !draft.Dirty) return;
        var pose = draft.Editor.Pose;
        await _store.SaveCalibrationAsync(scene, pose, token);
        draft.Saved = pose;
    }
}
