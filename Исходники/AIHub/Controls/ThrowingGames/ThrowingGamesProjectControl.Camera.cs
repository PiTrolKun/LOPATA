using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using AIHub.Services;
using AIHub.Services.ThrowingGames;
using Panel = System.Windows.Controls.Panel;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGamesProjectControl
{
    private ThrowingGameCameraControl? _cameraEditor;
    private ThrowingGameCameraControl? _sideCameraEditor;
    private ThrowingGameCameraControl? ActiveCamera =>
        _world?.Settings.Perspective == ThrowingGamePerspective.Side ? _sideCameraEditor : _cameraEditor;

    private void AttachThrowCamera(Panel host)
    {
        try
        {
            if (ActiveStand is { IsInputValid: true } stand)
            {
                var editor = new ThrowingGameCameraControl(_localize, stand,
                    ActiveCamera?.Settings ?? ThrowingGameProjects.ReadCamera(_project!, stand.IsSide));
                editor.Changed += () => ShowStatus("ThrowingGames.Project.Unsaved");
                if (stand.IsSide) _sideCameraEditor = editor;
                else _cameraEditor = editor;
                host.Children.Add(editor);
                return;
            }
        }
        catch (Exception error) when (IsTerrainReadError(error))
        {
            Trace.TraceWarning("Throwing game camera {0}: {1}.", ProjectId, error.GetType().Name);
        }
        host.Children.Add(new TextBlock
        {
            Text = _localize(ThrowingGameCameraControl.Prefix + "Failed"), TextWrapping = TextWrapping.Wrap
        });
    }

    private async Task SaveCameraDraftAsync()
    {
        await SaveCameraAsync(_cameraEditor, side: false);
        await SaveCameraAsync(_sideCameraEditor, side: true);

        async Task SaveCameraAsync(ThrowingGameCameraControl? editor, bool side)
        {
            var project = _project!;
            var saved = ThrowingGameProjects.ReadCamera(project, side);
            if ((editor?.Settings ?? saved) is not { } settings) return;
            if (settings.AimId is { } aim && !ThrowingGameProjects.ReadStandPlacements(project, side).Any(item => item.Id == aim))
                settings = settings with { AimId = null };
            if (settings == (saved ?? new ThrowingGameCameraSettings())) return;
            var token = ApplicationBackgroundOperations.ExitToken;
            _project = await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                return _store!.SaveCamera(project, settings, side);
            }, token);
        }
    }
}
