using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameLayout(
    double ViewX = 0,
    double ViewY = 0,
    double ViewWidth = 1,
    double ViewHeight = 1,
    double ShovelX = .2,
    double ShovelY = .65,
    double ShovelSize = .08,
    double EnemyX = .75,
    double EnemyY = .6);

internal sealed partial class ThrowingGameProjects
{
    private const string LayoutKey = "layout";
    private const string ExpandedImageKey = "expandedImage";
    private const string ExpansionVersionKey = "expansionVersion";
    private const string WorldExpansionsDirectory = "world-expansions";

    internal static ThrowingGameLayout ReadWorldLayout(ThrowingGameProject project)
    {
        var value = ReadWorld(project)?[LayoutKey];
        if (value is null) return new();
        if (value is JsonObject && value.Deserialize<ThrowingGameLayout>(Json) is { } layout && IsValidWorldLayout(layout))
            return layout;

        throw new InvalidDataException("Некорректная разметка игрового мира.");
    }

    internal string? GetExpandedWorldImagePath(ThrowingGameProject project) =>
        GetWorldAssetPath(project, ExpandedImageKey, WorldExpansionsDirectory, @"\A[0-9a-f]{64}\.png\z");

    private static void ResetWorldLayout(JsonObject world)
    {
        world.Remove(LayoutKey);
        world.Remove(ExpandedImageKey);
    }

    private static void SaveWorldLayout(JsonObject world, string manifest, ThrowingGameLayout? layout, string? expandedImagePath,
        bool useOriginalImage)
    {
        if (layout is not null)
            world[LayoutKey] = JsonSerializer.SerializeToNode(layout, Json);
        if (useOriginalImage)
            world.Remove(ExpandedImageKey);
        if (expandedImagePath is null) return;

        var name = StoreWorldImage(manifest, expandedImagePath, WorldExpansionsDirectory, requiredExtension: ".png");
        world[ExpandedImageKey] = name;
        if (string.Equals(Path.GetFullPath(expandedImagePath), WorldImagePath(manifest, WorldExpansionsDirectory, name),
            StringComparison.OrdinalIgnoreCase)) return;

        var version = world[ExpansionVersionKey] switch
        {
            null => 0,
            JsonValue value when value.TryGetValue<long>(out var number) && number >= 0 => number,
            _ => throw new InvalidDataException("Некорректная версия расширенного мира.")
        };
        if (version == long.MaxValue)
            throw new IOException("Номера версий расширенного мира закончились.");

        world[ExpansionVersionKey] = version + 1;
    }

    private static bool IsValidWorldLayout(ThrowingGameLayout layout)
    {
        const double roundingTolerance = 1e-9;
        return Coordinate(layout.ViewX) && Coordinate(layout.ViewY)
            && layout.ViewWidth is > 0 and <= 1 && layout.ViewHeight is > 0 and <= 1
            && layout.ViewX + layout.ViewWidth <= 1 + roundingTolerance
            && layout.ViewY + layout.ViewHeight <= 1 + roundingTolerance
            && Coordinate(layout.ShovelX) && Coordinate(layout.ShovelY) && layout.ShovelSize is > 0 and <= 1
            && Coordinate(layout.EnemyX) && Coordinate(layout.EnemyY);

        static bool Coordinate(double value) => value is >= 0 and <= 1;
    }
}
