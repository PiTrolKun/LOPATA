using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private const string ObjectZonesPrefix = "ThrowingGames.ObjectZones.";
    private readonly Dictionary<ThrowingGameCollisionScene, ObjectZonesDraft> _objectZonesDrafts = [];
    private ContentControl? _objectZonesHost;
    private bool _objectZonesLoading;

    private sealed class ObjectZonesDraft(ThrowingGameObjectZonesControl editor)
    {
        internal ThrowingGameObjectZonesControl Editor { get; } = editor;
        internal bool HasPreviewSurface { get; set; }
        internal bool Dirty { get; set; }
    }

    private async Task LoadObjectZonesStageAsync(ContentControl host)
    {
        _objectZonesLoading = true;
        var status = new TextBlock { Text = _localize(ObjectZonesPrefix + "Loading"), TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(status, ObjectZonesPrefix + "LoadingStatus");
        host.Content = status;
        UpdateRefinementControls();
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var scene = await _store!.GetCollisionSceneAsync(_project!, token);
            if (!_objectZonesDrafts.TryGetValue(scene, out var draft))
            {
                var saved = await _store.LoadObjectZonesAsync(scene, token);
                var editor = new ThrowingGameObjectZonesControl(_localize, saved ?? ThrowingGameObjectZones.Empty);
                draft = new(editor);
                editor.Changed += () =>
                {
                    draft.Dirty = true;
                    ShowStatus("ThrowingGames.Project.Unsaved");
                };
                editor.CompletionChanged += UpdateStageNext;
                _objectZonesDrafts.Add(scene, draft);
            }

            if (scene.Camera.View == ThrowingGamePerspective.Top
                && _calibrationDrafts.TryGetValue(scene, out var top) && top.Surface?.Mesh is { } mesh)
            {
                draft.Editor.SetTop(mesh, top.Editor.Pose.Gravity?.SceneToLevel ?? Matrix3D.Identity, scene.Layout);
                draft.HasPreviewSurface = true;
            }
            else if (scene.Camera.View == ThrowingGamePerspective.Side
                && _sideAssembly is { } side && side.Scene == scene
                && _calibrationCollision is { Draft.Editor: ThrowingGameSideCollisionControl collision } active
                && active.Scene == scene)
            {
                draft.Editor.SetSide(collision.Frame, side.Assembly, scene.Layout);
                draft.HasPreviewSurface = true;
            }
            else if (draft.HasPreviewSurface)
            {
                // Do not advance on the previously viewed surface after the current one becomes unavailable.
                status.Text = _localize(ObjectZonesPrefix + "NoSupport");
                return;
            }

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
            Trace.TraceWarning("Throwing game object zones {0}: {1}.", ProjectId, error.GetType().Name);
            status.Text = _localize(ObjectZonesPrefix + "OpenFailed");
        }
        finally
        {
            _objectZonesLoading = false;
            UpdateRefinementControls();
        }
    }

    private async Task SaveObjectZonesDraftAsync()
    {
        if (!_objectZonesDrafts.Values.Any(draft => draft.Dirty)) return;
        var token = ApplicationBackgroundOperations.ExitToken;
        var scene = await _store!.GetCollisionSceneAsync(_project!, token);
        if (!_objectZonesDrafts.TryGetValue(scene, out var draft) || !draft.Dirty) return;
        await _store.SaveObjectZonesAsync(scene, draft.Editor.Zones, token);
        draft.Dirty = false;
    }
}
