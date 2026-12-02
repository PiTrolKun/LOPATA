using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameCalibrationProjection
{
    internal static Matrix3D ObjectRotation(ThrowingGameCalibrationPose pose)
    {
        var rotation = Matrix3D.Identity;
        rotation.Rotate(new Quaternion(new Vector3D(1, 0, 0), pose.RotationX));
        rotation.Rotate(new Quaternion(new Vector3D(0, 1, 0), pose.RotationY));
        rotation.Rotate(new Quaternion(new Vector3D(0, 0, 1), pose.RotationZ));
        return rotation;
    }

    internal static Matrix3D MannequinRotation(ThrowingGameCalibrationPose pose)
    {
        var rotation = ObjectRotation(pose);
        if (pose.Gravity is not { } gravity) return rotation;
        var levelToScene = gravity.SceneToLevel;
        levelToScene.Invert();
        rotation.Append(levelToScene);
        return rotation;
    }

    internal static Matrix3D SceneCamera(ThrowingGameTerrainCamera camera)
    {
        var horizontal = double.IsFinite(camera.Horizontal) ? camera.Horizontal : 0;
        var vertical = double.IsFinite(camera.Vertical) ? camera.Vertical : 0;
        var elevation = camera.Elevation is double angle && double.IsFinite(angle)
            ? Math.Clamp(angle, 0, 90)
            : camera.View == ThrowingGamePerspective.Top ? 90 : 0;
        var rotation = Matrix3D.Identity;
        if (camera.View == ThrowingGamePerspective.Side)
        {
            // The side-view horizon already defines the roll independently of its height.
            rotation.Rotate(new Quaternion(new Vector3D(1, 0, 0), vertical < 0 ? -elevation : elevation));
            rotation.Rotate(new Quaternion(new Vector3D(0, 0, 1), horizontal));
            return rotation;
        }

        // Use the same image-space inclination as the terrain normal. WPF uses up and toward-viewer for Y and Z.
        var length = Math.Sqrt(horizontal * horizontal + vertical * vertical);
        var dx = length > 1e-8 ? horizontal / length : 0;
        var dy = length > 1e-8 ? vertical / length : 1;
        var radians = elevation * Math.PI / 180;
        var verticalAxis = new Vector3D(-dx * Math.Cos(radians), dy * Math.Cos(radians), Math.Sin(radians));
        rotation.Rotate(AlignUp(verticalAxis));
        return rotation;
    }

    internal static Quaternion AlignUp(Vector3D direction)
    {
        var up = new Vector3D(0, 1, 0);
        var axis = Vector3D.CrossProduct(up, direction);
        var angle = Vector3D.AngleBetween(up, direction);
        return axis.LengthSquared > 1e-14
            ? new Quaternion(axis, angle)
            : angle > 90 ? new Quaternion(new Vector3D(1, 0, 0), 180) : Quaternion.Identity;
    }
}
