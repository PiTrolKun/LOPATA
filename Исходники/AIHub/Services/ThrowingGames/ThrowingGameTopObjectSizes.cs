namespace AIHub.Services.ThrowingGames;

internal readonly record struct ThrowingGameTopObjectSizes(double ShovelLength)
{
    internal const double OpponentRatio = 5;
    internal const double ShovelToThrowerRatio = .7;

    internal double OpponentHeight => ShovelLength * OpponentRatio;
    internal double ThrowerHeight => ShovelLength / ShovelToThrowerRatio;

    // The layout slider uses full-image height, while the terrain spans the start crop.
    internal static ThrowingGameTopObjectSizes From(ThrowingGameLayout layout, double terrainDepth) =>
        new(layout.ShovelSize / layout.ViewHeight * terrainDepth);
}
