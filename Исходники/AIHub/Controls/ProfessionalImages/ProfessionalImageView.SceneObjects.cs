using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Services.ProfessionalImages;
using ContextMenu = System.Windows.Controls.ContextMenu;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using MenuItem = System.Windows.Controls.MenuItem;
using Point = System.Windows.Point;

namespace AIHub.Controls.ProfessionalImages;

internal sealed partial class ProfessionalImageView
{
    private ProfessionalImageVersion? _sceneObjectsVersion;
    private HashSet<string> _sceneObjectIds = new(StringComparer.Ordinal);
    private MenuItem? _deleteSceneObjectItem;

    private IReadOnlySet<string> SceneObjectIds
    {
        get
        {
            var current = _project?.CurrentVersion;
            if (ReferenceEquals(_sceneObjectsVersion, current)) return _sceneObjectIds;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (current?.Layers is { } layers && _project is { } project)
            {
                ids.UnionWith(_store.GetLineage(project, current).Select(SceneObjectFromAcceptance).OfType<string>());
                ids.IntersectWith(layers.Where(layer => layer.Visible).Select(layer => layer.Id));
            }
            _sceneObjectIds = ids;
            _sceneObjectsVersion = current;
            return _sceneObjectIds;
        }
    }

    // The accepted overlay's layer ID stays the same through later geometry edits and project reopen.
    private static string? SceneObjectFromAcceptance(ProfessionalImageVersion version) =>
        version.CandidateId is not null &&
        version.Provenance?.Parameters.GetValueOrDefault("editorPreset") == nameof(EditTask.PlaceOverlay) &&
        version.Layers?.FirstOrDefault() is { Asset: not null, Replace: null } layer ? layer.Id : null;

    private bool IsSceneObjectLayer(ProfessionalImageLayerPixels layer) => SceneObjectIds.Contains(layer.Layer.Id);

    private void SelectNewSceneLayer(ProfessionalImageVersion version)
    {
        if (SceneObjectFromAcceptance(version) is not { } id) return;
        SelectCanvasTool(EditTask.Manual);
        SelectSceneObject(id);
    }

    private bool SelectSceneObjectAt(Point pointer)
    {
        if (!CanEditGeometry || SelectedTask.Kind != EditTask.Manual ||
            LayerUnder(pointer, includeWhole: true, preferSelected: false) is not { } hit || !IsSceneObjectLayer(hit))
            return false;
        SelectSceneObject(hit.Layer.Id);
        return true;
    }

    private void SelectSceneObject(string id)
    {
        ClearSelection();
        SetSceneSelectionMode(transformObject: true);
        SelectLayerRows([id]);
        DrawRegions();
        UpdateCommands();
        _workSurface.Focus();
    }

    private string? SelectedSceneObjectId => _layersEditable && CanEditGeometry && TransformActive &&
        _frameDrag is null && _transformDrag is null && SelectedCanvasLayer is { } id && SceneObjectIds.Contains(id) ? id : null;

    private bool DeleteSelectedSceneObject()
    {
        if (SelectedSceneObjectId is not { } id) return false;
        SetSceneSelectionMode();
        ChangeLayerLayout(layers => layers.Where(layer => layer.Id != id).ToArray(), []);
        return true;
    }

    private void ConfigureSceneObjectMenu()
    {
        if (_deleteSceneObjectItem is null)
        {
            _deleteSceneObjectItem = new MenuItem { Template = FlatListTemplates.Item, InputGestureText = "Delete" };
            AutomationProperties.SetAutomationId(_deleteSceneObjectItem, "ThrowingGames.Refine.DeleteObject");
            _deleteSceneObjectItem.Click += (_, _) => Safe(() => DeleteSelectedSceneObject());
            var menu = new ContextMenu { Template = FlatListTemplates.Menu };
            menu.SetResourceReference(ContextMenu.BackgroundProperty, "PanelBrush");
            menu.SetResourceReference(ContextMenu.ForegroundProperty, "TextPrimaryBrush");
            menu.Items.Add(_deleteSceneObjectItem);
            _workSurface.ContextMenu = menu;
            _workSurface.ContextMenuOpening += (_, args) => Safe(() =>
            {
                var selected = args.CursorLeft == -1 && args.CursorTop == -1
                    ? SelectedSceneObjectId is not null
                    : _frameDrag is null && _transformDrag is null && SelectSceneObjectAt(Mouse.GetPosition(_workSurface));
                args.Handled = !selected;
            });
        }
        _deleteSceneObjectItem.Header = SceneText("DeleteObject");
    }

    private void SceneCanvasKeyDown(object sender, KeyEventArgs args)
    {
        if (args.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            Safe(() => args.Handled = DeleteSelectedSceneObject());
        else if (Keyboard.Modifiers == ModifierKeys.Control && args.Key is Key.Z or Key.Y)
        {
            var redo = args.Key == Key.Y;
            args.Handled = (redo ? _sceneRedo : _sceneUndo).IsEnabled;
            if (args.Handled) Safe(() => NavigateSceneHistory(redo));
        }
    }
}
