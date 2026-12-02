using System.Windows.Controls;
using System.Windows.Input;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideSceneViewport
{
    private ThrowingGameCameraPose? _authoredCamera;
    private Action<ThrowingGameCameraPose>? _cameraEdited;
    internal bool CanEditCamera { get; set; }
    internal Viewport3D ProjectionViewport => _viewport;
    internal bool HasSceneTextures => _materials is not null;
    internal event Action? SceneTexturesChanged;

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

    internal bool MoveCamera(Key key, bool fast)
    {
        if (!CanEditCamera || _authoredCamera is not { } camera
            || ThrowingGameCameraNavigation.Move(camera, key, fast) is not { } moved) return false;
        EditCamera(moved);
        return true;
    }

    internal void ShowCamera(ThrowingGameCameraPose camera)
    {
        _authoredCamera = camera;
        UpdateCamera();
    }

    private void EditCamera(ThrowingGameCameraPose camera)
    {
        if (!CanEditCamera || !camera.IsValid) return;
        ShowCamera(camera);
        _cameraEdited?.Invoke(camera);
    }
}
