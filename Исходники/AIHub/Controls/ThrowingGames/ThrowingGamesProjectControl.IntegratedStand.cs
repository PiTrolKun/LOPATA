using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Panel = System.Windows.Controls.Panel;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ThrowingGameStandControl? _integratedStand;
    private ThrowingGameStandControl? _sideStand;
    private bool _standDirty;
    private bool _sideStandDirty;
    private ThrowingGameStandControl? ActiveStand => _world?.Settings.Perspective == ThrowingGamePerspective.Side ? _sideStand : _integratedStand;

    private void AttachIntegratedStand(Panel host, bool fromCamera)
    {
        if (fromCamera && ActiveStand is { Parent: Panel previous } standBack)
        {
            previous.Children.Remove(standBack);
            host.Children.Add(standBack);
            return;
        }
        if (_world?.Settings.Perspective == ThrowingGamePerspective.Side)
        {
            AttachSideStand(host);
            return;
        }
        if (_launcherStageContext is not { Scene: { } scene, Mesh: { } mesh } context)
        {
            ExplainStandUnavailable(host, "NoScene");
            return;
        }

        try
        {
            var project = _project!;
            var launcher = _launcherEditor?.Settings ?? ThrowingGameProjects.ReadLauncher(project);
            var target = _roundTargetEditor?.Settings ?? ThrowingGameProjects.ReadRoundTarget(project);
            var artwork = ReadStandTargetArtwork(project, target);
            var parts = _partsEditor?.Parts ?? ThrowingGameProjects.ReadParts(project);
            var saved = _integratedStand?.Placements ?? ThrowingGameProjects.ReadStandPlacements(project);
            var ids = parts.Select(part => part.Id).ToHashSet();
            var placements = saved.Where(item => ids.Contains(item.PartId)).ToArray();
            var reference = _launcherEditor?.Reference;
            var stand = new ThrowingGameStandControl(_localize, scene, mesh, context.Frame, context.Appearance,
                context.Shovel, launcher, target, artwork, parts, placements, ReadStandPartTexture,
                (instances, aimedPart, token) => ThrowingGameStand.Run(scene, context.Shovel, launcher, target, reference,
                    instances, aimedPart, token));
            _integratedStand = stand;
            _createGameScene = () => new(new ThrowingGameTopCameraPlayback(stand), context.Shovel,
                ThrowingGamePlayField.Top(scene, stand.CameraAnimation, context.Shovel, launcher, target, reference, stand.CameraInstances),
                stand.CameraAnimation.Sample(0, 0, ThrowingGameLauncherPlayback.Combined).ShovelPose.Transform(context.Shovel.Center.ToPoint()));
            stand.Changed += () =>
            {
                if (!ReferenceEquals(_integratedStand, stand)) return;
                _standDirty = true;
                ShowStatus("ThrowingGames.Project.Unsaved");
                UpdateStageNext();
            };
            if (placements.Length != saved.Length)
            {
                _standDirty = true;
                ShowStatus("ThrowingGames.Project.Unsaved");
            }
            host.Children.Add(stand);
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game integrated stand {0}: {1}.", ProjectId, error.GetType().Name);
            ExplainStandUnavailable(host, "OpenFailed");
        }
    }

    private void AttachSideStand(Panel host)
    {
        if (_cannonStageContext is not { TargetAnchor: { } marker } context || _cannonEditor is not { } cannon)
        {
            ExplainStandUnavailable(host, "SideNoScene");
            return;
        }
        try
        {
            var project = _project!;
            var setup = cannon.Settings;
            var settings = _roundTargetEditor?.Settings ?? ThrowingGameProjects.ReadRoundTarget(project);
            var artwork = ReadStandTargetArtwork(project, settings);
            var parts = _partsEditor?.Parts ?? ThrowingGameProjects.ReadParts(project);
            var saved = _sideStand?.Placements ?? ThrowingGameProjects.ReadStandPlacements(project, side: true);
            var ids = parts.Select(part => part.Id).ToHashSet();
            var placements = saved.Where(item => ids.Contains(item.PartId)).ToArray();
            var (anchor, target, _) = context.Scene.CreateTarget(setup, marker,
                context.Scene.ShovelLength * settings.DiameterInShovels, settings.CenterSoftness);
            var view = new ThrowingGameSideStandView(context, setup, anchor, target, settings, artwork);
            var stand = new ThrowingGameStandControl(_localize, null, null, null, context.Appearance,
                context.Shovel, null, settings, artwork, parts, placements, ReadStandPartTexture,
                (instances, aimedPart, token) => ThrowingGameSideStand.Run(context.Scene, setup, context.Shovel,
                    target, settings.Points, instances, aimedPart, token), view);
            _sideStand = stand;
            _createGameScene = () =>
            {
                var preview = stand.CreateSideCameraView();
                return new(new ThrowingGameSideCameraPlayback(preview), context.Shovel,
                    ThrowingGamePlayField.Side(context.Scene, setup, context.Shovel, target, settings.Points, stand.CameraInstances),
                    default, preview.AimForGame);
            };
            stand.Changed += () =>
            {
                if (!ReferenceEquals(_sideStand, stand)) return;
                _sideStandDirty = true;
                ShowStatus("ThrowingGames.Project.Unsaved");
                UpdateStageNext();
            };
            if (placements.Length != saved.Length)
            {
                _sideStandDirty = true;
                ShowStatus("ThrowingGames.Project.Unsaved");
            }
            host.Children.Add(stand);
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game side stand {0}: {1}.", ProjectId, error.GetType().Name);
            ExplainStandUnavailable(host, "OpenFailed");
        }
    }

    private void ExplainStandUnavailable(Panel host, string key)
    {
        var status = new TextBlock { Text = _localize("ThrowingGames.IntegratedStand." + key), TextWrapping = TextWrapping.Wrap };
        status.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        host.Children.Add(status);
    }

    private BitmapSource? ReadStandTargetArtwork(ThrowingGameProject project, ThrowingGameRoundTargetSettings target)
    {
        try
        {
            var file = _roundTargetEditor?.FaceImportPath ?? _store!.ResolveRoundTargetFace(project, target);
            return file is null ? null : ThrowingGamePerspectiveRaster.ReadImage(file, 1024);
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game stand target texture {0}: {1}.", ProjectId, error.GetType().Name);
            return null;
        }
    }

    private BitmapSource? ReadStandPartTexture(string name)
    {
        if (_partsEditor is not null) return _partsEditor.PreviewTexture(name);
        try { return ThrowingGamePerspectiveRaster.ReadImage(_store!.ResolvePartTexture(_project!, name), 768); }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game stand part texture {0}: {1}.", ProjectId, error.GetType().Name);
            return null;
        }
    }

    private async Task SaveStandDraftAsync()
    {
        await SavePlacementsAsync(_integratedStand, _standDirty, side: false);
        _standDirty = false;
        await SavePlacementsAsync(_sideStand, _sideStandDirty, side: true);
        _sideStandDirty = false;

        async Task SavePlacementsAsync(ThrowingGameStandControl? stand, bool dirty, bool side)
        {
            if (stand is null) return;
            var project = _project!;
            var ids = ThrowingGameProjects.ReadParts(project).Select(part => part.Id).ToHashSet();
            var placements = stand.Placements.Where(placement => ids.Contains(placement.PartId)).ToArray();
            if (!dirty && placements.Length == stand.Placements.Length) return;
            var token = ApplicationBackgroundOperations.ExitToken;
            _project = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return _store!.SaveStandPlacements(project, placements, side);
            }, token);
        }
    }
}
