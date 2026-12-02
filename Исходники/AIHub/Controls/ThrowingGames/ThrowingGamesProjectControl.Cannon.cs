using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Panel = System.Windows.Controls.Panel;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ThrowingGameCannonControl? _cannonEditor;
    private ThrowingGameCannonStageContext? _cannonStageContext;
    private bool _cannonDirty;

    private void AttachCannonEditor(Panel host)
    {
        _cannonStageContext = null;
        try
        {
            if (_sideAssembly is { } stage && stage.Assembly.Ground is { IsValid: true } ground
                && _calibrationDrafts.TryGetValue(stage.Scene, out var draft)
                && draft.Surface is { IsSide: true, SideAssembly: not null } surface
                && _projectileEditor is { IsInputValid: true } shovel)
            {
                var layout = stage.Scene.Layout;
                var scene = new ThrowingGameCannon(surface, ground, layout.ShovelSize / layout.ViewHeight * surface.SpanV);
                var placement = stage.Assembly.Data.Settings.Placement;
                var x = placement?.Shovel?.X ?? (layout.ShovelX - layout.ViewX) / layout.ViewWidth;
                var enemy = placement?.Enemy?.X ?? (layout.EnemyX - layout.ViewX) / layout.ViewWidth;
                var initial = new ThrowingGameCannonSettings(Math.Clamp(x, scene.Left, scene.Right), placement?.ShovelDepth ?? 0,
                    FacesLeft: enemy < x);
                var appearance = shovel.CreateAcceptedModel();
                var editor = new ThrowingGameCannonControl(_localize, scene, draft.Frame, appearance, shovel.Settings,
                    _cannonEditor?.Settings ?? ThrowingGameProjects.ReadCannon(_project!) ?? initial);
                var marker = placement?.Enemy ?? ThrowingGameSideObjectPlacement.InCrop(layout, layout.EnemyX, layout.EnemyY);
                Point3D? aim = marker is { } point && surface.TryAim(point.X, point.Y, out var goal)
                    ? new Point3D(goal.X, goal.Y, stage.Assembly.DepthInSceneWidths(placement?.EnemyDepth ?? 0) * surface.SpanX)
                    : null;
                _cannonStageContext = new(scene, draft.Frame, appearance, shovel.Settings, aim);
                editor.Changed += () => { _cannonDirty = true; ShowStatus("ThrowingGames.Project.Unsaved"); };
                _cannonEditor = editor;
                host.Children.Add(editor);
                return;
            }
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game cannon {0}: {1}.", ProjectId, error.GetType().Name);
        }
        host.Children.Add(new TextBlock { Text = _localize(ThrowingGameCannonControl.Prefix + "Unavailable"), TextWrapping = TextWrapping.Wrap });
    }

    private async Task SaveCannonDraftAsync()
    {
        if (!_cannonDirty || _cannonEditor is not { } editor) return;
        var settings = editor.Settings;
        var project = _project!;
        var token = ApplicationBackgroundOperations.ExitToken;
        _project = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            return _store!.SaveCannon(project, settings);
        }, token);
        _cannonDirty = false;
    }
}

internal sealed record ThrowingGameCannonStageContext(ThrowingGameCannon Scene, BitmapSource Frame,
    Model3D Appearance, ThrowingGameProjectileSettings Shovel, Point3D? TargetAnchor);
