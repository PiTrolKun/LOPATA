using System.Windows.Input;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal static class ThrowingGameCameraNavigation
{
    internal static ThrowingGameCameraPose? Move(ThrowingGameCameraPose camera, Key key, bool fast)
    {
        var up = new Vector3D(0, 1, 0);
        var right = new Vector3D(Math.Cos(camera.Yaw), 0, -Math.Sin(camera.Yaw));
        var forward = new Vector3D(-Math.Sin(camera.Yaw), 0, -Math.Cos(camera.Yaw));
        var step = camera.Width * (fast ? .15 : .045);
        var turn = fast ? .13 : .045;
        var move = key switch
        {
            Key.W => forward, Key.S => -forward, Key.A => -right, Key.D => right, Key.E => up, Key.Q => -up,
            _ => default
        };
        var yaw = key switch { Key.Left => turn, Key.Right => -turn, _ => 0 };
        var pitch = key switch { Key.Up => -turn, Key.Down => turn, _ => 0 };
        return move.LengthSquared == 0 && yaw == 0 && pitch == 0 ? null
            : ThrowingGameCameraPose.At(camera.Focus + move * step, camera.Yaw + yaw, camera.Pitch + pitch, camera.Width);
    }

    internal static void Project(OrthographicCamera camera, ThrowingGameCameraPose pose, Point3D sceneCenter, double diagonal)
    {
        var back = new Vector3D(Math.Sin(pose.Yaw) * Math.Cos(pose.Pitch),
            Math.Sin(pose.Pitch), Math.Cos(pose.Yaw) * Math.Cos(pose.Pitch));
        var right = new Vector3D(Math.Cos(pose.Yaw), 0, -Math.Sin(pose.Yaw));
        var distance = Math.Max(.01, 2 * diagonal + (sceneCenter - pose.Focus).Length);
        camera.Width = pose.Width;
        camera.Position = pose.Focus + back * distance;
        camera.LookDirection = -back;
        camera.UpDirection = Vector3D.CrossProduct(back, right);
        camera.NearPlaneDistance = .001;
        camera.FarPlaneDistance = 3 * distance;
    }
}
