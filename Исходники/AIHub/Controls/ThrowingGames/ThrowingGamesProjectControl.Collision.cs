using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private const string CollisionPrefix = "ThrowingGames.Collision.";
    private readonly Dictionary<(ThrowingGameCollisionScene Scene, string? TerrainPath), CollisionDraft> _collisionDrafts = [];
    private ContentControl? _collisionHost;
    private bool IsCollisionBusy { get; set; }

    private sealed class CollisionDraft(FrameworkElement editor, ThrowingGameTerrainResult? terrain = null)
    {
        public FrameworkElement Editor { get; } = editor;
        public ThrowingGameTerrainResult? Terrain { get; } = terrain;
        public bool Dirty { get; set; }
    }

    private async Task LoadCollisionAsync(ContentControl host)
    {
        IsCollisionBusy = true;
        _calibrationCollision = null;
        UpdateRefinementControls();
        var waiting = new TextBlock { Text = _localize(CollisionPrefix + "Loading"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10) };
        waiting.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(waiting, CollisionPrefix + "Status");
        host.Content = waiting;
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            // Commit a pending import or crop before binding authored geometry to its identity.
            if (!_restoringStep || _jumpingStage && HasPendingCollisionSceneChanges()) await PersistWorldAsync();
            var scene = await _store!.GetCollisionSceneAsync(_project!, token);
            ThrowingGameTerrainResult? terrain = null;
            if (scene.Camera.View == ThrowingGamePerspective.Top)
            {
                var input = new TerrainInput(scene.ProjectId, scene.SourcePath, scene.Layout, scene.Camera);
                terrain = _reviewedTerrain is { } current && input.Matches(current) && File.Exists(current.HeightPath) ? current
                    : await TerrainWork.FindLatestAsync(scene.ProjectId, scene.SourcePath, scene.Layout, scene.Camera, token);
            }
            var key = (scene, terrain?.HeightPath);
            if (!_collisionDrafts.TryGetValue(key, out var draft))
            {
                draft = scene.Camera.View == ThrowingGamePerspective.Top
                    ? await LoadTopCollisionAsync(scene, terrain, token)
                    : await LoadSideCollisionAsync(scene, token);
                _collisionDrafts.Add(key, draft);
            }
            if (draft.Editor is ThrowingGameSideCollisionControl side)
                side.SetSuggestionTerrain(await FindSideTerrainAsync(scene, token));
            if (draft.Editor.Parent is ContentControl previous) previous.Content = null;
            host.Content = draft.Editor;
            _calibrationCollision = (scene, draft);
            if (draft.Dirty) ShowStatus("ThrowingGames.Project.Unsaved");
        }
        catch (OperationCanceledException)
        {
            waiting.Text = _localize(CollisionPrefix + "Canceled");
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game collision {0}: {1}.", ProjectId, error.GetType().Name);
            waiting.Text = _localize(CollisionPrefix + "OpenFailed");
        }
        finally
        {
            IsCollisionBusy = false;
            UpdateRefinementControls();
        }
    }

    private bool HasPendingCollisionSceneChanges() =>
        _world!.Settings != _project!.WorldSettings || !SameFile(CurrentSource, _savedSource)
        || _gameLayout is { } layout && (layout.Layout != _project.WorldLayout
            || _world.Settings.ExpandWorld && !SameFile(layout.ImagePath, _store!.GetExpandedWorldImagePath(_project) ?? CurrentBasis));

    private async Task<CollisionDraft> LoadTopCollisionAsync(ThrowingGameCollisionScene scene,
        ThrowingGameTerrainResult? terrain, CancellationToken token)
    {
        var settings = terrain is not null ? await _store!.LoadTopCollisionAsync(scene, terrain, token) : null;
        CollisionDraft? draft = null;
        var control = new ThrowingGameTopCollisionControl(_localize, _ =>
        {
            if (draft?.Terrain is not null) MarkCollisionChanged(draft);
        });
        draft = new(control, terrain);
        control.SetTerrain(terrain, settings ?? new(), _preparedTopTerrain?.Terrain == terrain ? _preparedTopTerrain?.Map : null);
        await control.WhenReady.WaitAsync(token);
        draft.Dirty = settings is null && control.CurrentMesh is { TriangleCount: > 0 };
        return draft;
    }

    private async Task<CollisionDraft> LoadSideCollisionAsync(ThrowingGameCollisionScene scene, CancellationToken token)
    {
        var saved = await _store!.LoadSideCollisionAsync(scene, token);
        var data = saved ?? await _store.LoadCompatibleSideCollisionAsync(scene, token);
        var image = await Task.Run(() => ThrowingGamePerspectiveRaster.ReadImage(scene.SourcePath, 2048), token);
        var control = new ThrowingGameSideCollisionControl(_localize, image, scene.Layout, data);
        var draft = new CollisionDraft(control) { Dirty = saved is null };
        control.Changed += () => MarkCollisionChanged(draft);
        return draft;
    }

    private void MarkCollisionChanged(CollisionDraft draft)
    {
        draft.Dirty = true;
        ShowStatus("ThrowingGames.Project.Unsaved");
        UpdateStageNext();
    }

    private async Task SaveCollisionDraftsAsync()
    {
        if (!_collisionDrafts.Values.Any(draft => draft.Dirty)) return;
        var token = ApplicationBackgroundOperations.ExitToken;
        var scene = await _store!.GetCollisionSceneAsync(_project!, token);
        foreach (var (key, draft) in _collisionDrafts)
        {
            if (!draft.Dirty || key.Scene != scene) continue;
            if (draft.Editor is ThrowingGameSideCollisionControl side)
                await _store.SaveSideCollisionAsync(scene, side.GetSnapshot(), token);
            else if (draft.Editor is ThrowingGameTopCollisionControl top && draft.Terrain is { } terrain)
            {
                await top.WhenReady.WaitAsync(token);
                if (top.CurrentMesh is not { TriangleCount: > 0 })
                    throw new InvalidDataException(CollisionPrefix + "InvalidData");
                await _store.SaveTopCollisionAsync(scene, terrain, top.Settings, token);
            }
            draft.Dirty = false;
        }
    }

    private void ConfigureCollision(Func<string, string> localize)
    {
        foreach (var draft in _collisionDrafts.Values)
        {
            if (draft.Editor is ThrowingGameTopCollisionControl top) top.Configure(localize);
            if (draft.Editor is ThrowingGameSideCollisionControl side) side.Configure(localize);
        }
    }
}
