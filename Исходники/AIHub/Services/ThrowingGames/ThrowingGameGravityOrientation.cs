using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

/// <summary>Scene pitch about X and roll about Z, in degrees, applied in that order.</summary>
internal sealed record ThrowingGameGravityOrientation(double Pitch = 0, double Roll = 0)
{
    internal const double MaximumTilt = 75;

    internal bool IsValid => Pitch is >= -MaximumTilt and <= MaximumTilt
        && Roll is >= -MaximumTilt and <= MaximumTilt;

    internal Matrix3D SceneToLevel
    {
        get
        {
            var rotation = Matrix3D.Identity;
            if (!IsValid) return rotation;
            rotation.Rotate(new Quaternion(new Vector3D(1, 0, 0), Pitch));
            rotation.Rotate(new Quaternion(new Vector3D(0, 0, 1), Roll));
            return rotation;
        }
    }

    internal Vector3D Up
    {
        get
        {
            var levelToScene = SceneToLevel;
            levelToScene.Invert();
            return levelToScene.Transform(new Vector3D(0, 1, 0));
        }
    }
}
