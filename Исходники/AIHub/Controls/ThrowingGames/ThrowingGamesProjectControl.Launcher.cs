using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Panel = System.Windows.Controls.Panel;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ThrowingGameLauncherControl? _launcherEditor;
    private ContentControl? _launcherHost;
    private bool _launcherDirty;
    private bool _launcherLoading;
    private LauncherStageContext? _launcherStageContext;

    private sealed record LauncherStageContext(ThrowingGameLauncherScene? Scene, MeshGeometry3D? Mesh, BitmapSource? Frame,
        ThrowingGameProjectileSettings Shovel, Model3D Appearance, ThrowingGameTopObjectSizes Sizes);

    private async Task LoadLauncherStageAsync(ContentControl host)
    {
        _launcherLoading = true;
        _launcherStageContext = null;
        UpdateRefinementControls();
        var status = new TextBlock { Text = _localize(ThrowingGameLauncherControl.Prefix + "Loading"), TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(status, ThrowingGameLauncherControl.Prefix + "Loading");
        host.Content = status;
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var project = _project!;
            var projectile = _projectileEditor!;
            var shovel = projectile.Settings;
            var appearance = projectile.CreateAcceptedModel();
            var scene = await _store!.GetCollisionSceneAsync(project, token);
            _calibrationDrafts.TryGetValue(scene, out var draft);
            var zones = _objectZonesDrafts.TryGetValue(scene, out var objects)
                ? objects.Editor.Zones : await _store.LoadObjectZonesAsync(scene, token) ?? ThrowingGameObjectZones.Empty;
            var context = ThrowingGameLauncherScene.Create(draft?.Surface, scene.Layout, draft?.Editor.Pose ?? new(),
                zones, out var availability);
            var terrain = _calibrationCollision is { } source && source.Scene == scene ? source.Draft.Terrain : null;
            var preview = context is null ? default : await Task.Run(() =>
                (Mesh: ThrowingGameTopCollisionControl.BuildGeometry(context.Mesh, token),
                    Frame: terrain is null ? null : ThrowingGameTopCollisionControl.TryReadTexture(terrain)), token);
            if (!ReferenceEquals(host, _launcherHost)) return;
            if (_launcherEditor is null)
            {
                _launcherEditor = new ThrowingGameLauncherControl(_localize, ThrowingGameProjects.ReadLauncher(project), shovel, appearance);
                _launcherEditor.Changed += () =>
                {
                    _launcherDirty = true;
                    ShowStatus("ThrowingGames.Project.Unsaved");
                };
                _launcherEditor.ValidityChanged += UpdateStageNext;
            }
            else if (_launcherEditor.Parent is ContentControl previous) previous.Content = null;
            else if (_launcherEditor.Parent is Panel panel) panel.Children.Remove(_launcherEditor);
            var sizes = ThrowingGameLauncherScene.SizesInMetres(draft?.Surface, scene.Layout);
            _launcherStageContext = new(context, preview.Mesh, preview.Frame, shovel, appearance, sizes);
            _launcherEditor.SetContext(shovel, appearance, context, availability, preview.Mesh, preview.Frame, sizes);
            host.Content = _launcherEditor;
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game launcher {0}: {1}.", ProjectId, error.GetType().Name);
            status.Text = _localize(ThrowingGameLauncherControl.Prefix + "OpenFailed");
        }
        finally
        {
            if (ReferenceEquals(host, _launcherHost))
            {
                _launcherLoading = false;
                UpdateRefinementControls();
            }
        }
    }

    private async Task SaveLauncherDraftAsync()
    {
        if (!_launcherDirty || _launcherEditor is not { IsInputValid: true } editor) return;
        var project = _project!;
        var settings = editor.Settings;
        var token = ApplicationBackgroundOperations.ExitToken;
        _project = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            return _store!.SaveLauncher(project, settings);
        }, token);
        _launcherDirty = false;
    }
}
