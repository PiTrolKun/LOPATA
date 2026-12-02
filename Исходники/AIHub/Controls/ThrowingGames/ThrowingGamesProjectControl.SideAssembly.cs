using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private const string SideAssemblyPrefix = "ThrowingGames.SideAssembly.";
    private ContentControl? _sideAssemblyHost;
    private ThrowingGameSideSceneAssemblyControl? _sideAssemblyEditor;
    private bool _sideAssemblyLoading;
    private (ThrowingGameCollisionScene Scene, ThrowingGameSideSceneAssembly Assembly, ThrowingGameTerrainResult? Terrain)? _sideAssembly;

    private async Task LoadSideAssemblyAsync(ContentControl host)
    {
        _sideAssembly = null;
        var status = new TextBlock { Text = _localize(SideAssemblyPrefix + "Loading"), TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        AutomationProperties.SetAutomationId(status, SideAssemblyPrefix + "Status");
        host.Content = status;
        _sideAssemblyLoading = true;
        UpdateRefinementControls();
        try
        {
            if (_calibrationCollision is not { Draft.Editor: ThrowingGameSideCollisionControl side } source)
            {
                status.Text = _localize(SideAssemblyPrefix + "OpenFailed");
                return;
            }

            var token = ApplicationBackgroundOperations.ExitToken;
            var terrain = await FindSideTerrainAsync(source.Scene, token);
            var data = side.GetSnapshot();
            var assembly = await Task.Run(() => ThrowingGameSideSceneAssembly.Build(data, terrain, token), token);
            var fingerprint = ThrowingGameSideRepair.Fingerprint(source.Scene, assembly);
            assembly = assembly with { Repairs = _store!.ReadSideRepairs(_project!, fingerprint) };
            var editor = new ThrowingGameSideSceneAssemblyControl(_localize, side.Frame, assembly, source.Scene.Layout,
                ground => ChangeSideGroundAsync(side, ground), settings => ChangeSideAssemblySettings(side, settings));
            _sideAssembly = (source.Scene, assembly, terrain);
            _sideAssemblyEditor = editor;
            ConfigureSideRepair(editor, source.Scene, side.Frame, fingerprint);
            host.Content = editor;
        }
        catch (OperationCanceledException)
        {
            status.Text = _localize("ThrowingGames.Collision.Canceled");
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game side assembly {0}: {1}.", ProjectId, error.GetType().Name);
            status.Text = _localize(SideAssemblyPrefix + "OpenFailed");
        }
        finally
        {
            _sideAssemblyLoading = false;
            UpdateRefinementControls();
        }
    }

    private void ChangeSideAssemblySettings(ThrowingGameSideCollisionControl side, ThrowingGameSideCollisionSettings settings)
    {
        if (_sideAssemblyLoading || _sideAssembly is not { } current || _sideAssemblyEditor is not { } editor
            || current.Assembly.Data.Settings == settings) return;
        var assembly = current.Assembly with { Data = current.Assembly.Data with { Settings = settings } };
        _sideAssembly = (current.Scene, assembly, current.Terrain);
        side.SetSceneSettings(settings);
        editor.SetAssembly(assembly);
    }

    private async Task<bool> ChangeSideGroundAsync(ThrowingGameSideCollisionControl side, ThrowingGameSideGround? ground)
    {
        if (_sideAssemblyLoading || _sideAssembly is not { } current || _sideAssemblyEditor is not { } editor)
            return false;
        _sideAssemblyLoading = true;
        UpdateRefinementControls();
        try
        {
            var token = ApplicationBackgroundOperations.ExitToken;
            var data = current.Assembly.Data with { Settings = current.Assembly.Data.Settings with { Ground = ground } };
            var assembly = (await Task.Run(() => ThrowingGameSideSceneAssembly.Build(data, current.Terrain, token), token))
                with { Repairs = current.Assembly.Repairs };
            editor.SetAssembly(assembly);
            side.SetGround(ground);
            _sideAssembly = (current.Scene, assembly, current.Terrain);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game side ground {0}: {1}.", ProjectId, error.GetType().Name);
            return false;
        }
        finally
        {
            _sideAssemblyLoading = false;
            UpdateRefinementControls();
        }
    }

    private async Task<ThrowingGameTerrainResult?> FindSideTerrainAsync(ThrowingGameCollisionScene scene, CancellationToken token)
    {
        try
        {
            var input = new TerrainInput(scene.ProjectId, scene.SourcePath, scene.Layout, scene.Camera);
            return _reviewedTerrain is { } current && input.Matches(current) ? current
                : await TerrainWork.FindSideGeometryAsync(scene.ProjectId, scene.SourcePath, scene.Layout, scene.Camera, token);
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game side depth {0}: {1}.", ProjectId, error.GetType().Name);
            return null;
        }
    }
}
