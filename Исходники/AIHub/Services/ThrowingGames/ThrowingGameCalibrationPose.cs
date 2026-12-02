using System.Text.Json.Serialization;

namespace AIHub.Services.ThrowingGames;

/// <summary>Floor contact in the selected crop and rotations in degrees, applied in X, Y, Z order.</summary>
internal sealed record ThrowingGameCalibrationPose(double FootU = .5, double FootV = .62,
    double RotationX = 0, double RotationY = 0, double RotationZ = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThrowingGameGravityOrientation? Gravity = null)
{
    internal const double MinimumRotation = -180;
    internal const double MaximumRotation = 180;

    internal bool IsValid => FootU is >= 0 and <= 1 && FootV is >= 0 and <= 1
        && RotationX is >= MinimumRotation and <= MaximumRotation
        && RotationY is >= MinimumRotation and <= MaximumRotation
        && RotationZ is >= MinimumRotation and <= MaximumRotation
        && (Gravity is null or { IsValid: true });
}
