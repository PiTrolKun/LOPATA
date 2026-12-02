using System.Text.Json.Serialization;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameCollisionScene(string ProjectId, string SourcePath, string SourceHash,
    ThrowingGameLayout Layout, ThrowingGameTerrainCamera Camera, string PerspectiveVariantId);

internal sealed record ThrowingGameTopCollisionSettings(double HeightFactor = 1, int Density = 256)
{
    internal const double MinimumHeightFactor = .25;
    internal const double MaximumHeightFactor = 3;
    internal const int OriginalDensity = 0;
    internal const int MinimumDensity = 32;
    internal const int MaximumDensity = 1024;

    internal bool IsValid => HeightFactor is >= MinimumHeightFactor and <= MaximumHeightFactor
        && Density is OriginalDensity or >= MinimumDensity and <= MaximumDensity;
}

internal sealed record ThrowingGameSideCollisionSettings(double ForegroundDistance = 1, double BackgroundDistance = 1,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThrowingGameSideGround? Ground = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThrowingGameSideObjectPlacement? Placement = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CloseFloorEdges = false)
{
    internal const double MaximumDistance = 10_000;

    internal bool IsValid => ForegroundDistance is >= 0 and <= MaximumDistance
        && BackgroundDistance is >= 0 and <= MaximumDistance && (Ground is null || Ground.IsValid)
        && (Placement is null || Placement.IsValid);
}

internal sealed record ThrowingGameSideCollisionData(int Width, int Height, byte[] Foreground, byte[] Middle,
    byte[] Background, ThrowingGameSideCollisionSettings Settings, byte[]? FloorOverrides = null,
    byte[]? ObstacleOverrides = null)
{
    internal const int MaximumSide = 1024;

    internal static bool ValidSize(int width, int height) => width is >= 1 and <= MaximumSide
        && height is >= 1 and <= MaximumSide;

    internal bool ValidOverrides(CancellationToken token)
    {
        if (FloorOverrides is null && ObstacleOverrides is null) return true;
        var size = Width * Height;
        if (FloorOverrides is { } floor && floor.Length != size
            || ObstacleOverrides is { } obstacles && obstacles.Length != size) return false;
        for (var index = 0; index < size; index++)
        {
            if ((index & 0xfff) == 0) token.ThrowIfCancellationRequested();
            if ((FloorOverrides?[index] ?? 0) + (ObstacleOverrides?[index] ?? 0) > 1) return false;
        }
        return true;
    }

    /// <summary>Samples the game plane in normalized crop coordinates. Decorative planes have no collision effect.</summary>
    internal bool IsSolid(double u, double v)
    {
        if (!ValidSize(Width, Height) || Middle?.Length != Width * Height
            || u is not (>= 0 and <= 1) || v is not (>= 0 and <= 1)) return false;
        var x = Math.Min(Width - 1, (int)(u * Width));
        var y = Math.Min(Height - 1, (int)(v * Height));
        return Middle[y * Width + x] == 1;
    }
}
