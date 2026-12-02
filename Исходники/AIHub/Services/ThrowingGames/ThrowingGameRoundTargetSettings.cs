using System.Text.Json.Serialization;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameRoundTargetSettings(double DiameterInShovels = 2, double CenterSoftness = 100,
    int Points = 1, bool Placed = false, string? FaceFile = null, bool Stretch = false, double Zoom = 1,
    double OffsetX = 0, double OffsetY = 0)
{
    internal const double MinimumDiameter = .3;
    internal const double MaximumDiameter = 12;
    internal const int MaximumPoints = 10_000;
    internal const double MaximumZoom = 4;

    [JsonIgnore]
    internal bool IsValid => DiameterInShovels is >= MinimumDiameter and <= MaximumDiameter
        && CenterSoftness is >= 0 and <= 100 && Points is >= 0 and <= MaximumPoints
        && Zoom is >= 1 and <= MaximumZoom && OffsetX is >= -1 and <= 1 && OffsetY is >= -1 and <= 1
        && (FaceFile is null || IsFaceFile(FaceFile));

    internal static bool IsFaceFile(string name) => name.Length == 68
        && name.AsSpan(64) is ".png" or ".jpg" or ".bmp" or ".tif" or ".gif"
        && name.Take(64).All(ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');
}
