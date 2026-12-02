using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameLauncherViewport
{
    private ThrowingGameCameraPose? _authoredCamera;
    private Action<ThrowingGameCameraPose>? _cameraEdited;
    internal bool CanEditCamera { get; set; }
    internal Viewport3D ProjectionViewport => _view;

    internal void EnableCameraEditor(Action<ThrowingGameCameraPose> edited)
    {
        _cameraEdited = edited;
        Focusable = true;
        PreviewKeyDown += (_, args) =>
        {
            if ((Keyboard.Modifiers & ~ModifierKeys.Shift) == 0
                && MoveCamera(args.Key, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))) args.Handled = true;
        };
    }

    internal void ShowCamera(ThrowingGameCameraPose camera)
    {
        _authoredCamera = camera;
        UpdateCamera();
    }

    internal bool MoveCamera(Key key, bool fast)
    {
        if (!CanEditCamera || _authoredCamera is not { } camera
            || ThrowingGameCameraNavigation.Move(camera, key, fast) is not { } moved) return false;
        EditCamera(moved);
        return true;
    }

    private void EditCamera(ThrowingGameCameraPose camera)
    {
        if (!camera.IsValid) return;
        ShowCamera(camera);
        _cameraEdited?.Invoke(camera);
    }

    private void ApplyAuthoredCamera(ThrowingGameCameraPose camera, Point3D sceneCenter, Size3D sceneSize) =>
        ThrowingGameCameraNavigation.Project(_camera, camera, sceneCenter, ((Vector3D)sceneSize).Length);
}
