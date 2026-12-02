using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGamePerspectiveVariant(string Id, ThrowingGameTilt Tilt, bool FromAi, ThrowingGameHorizon? Horizon = null);
internal sealed record ThrowingGamePerspectiveChange(string? VariantId, string? ImagePath = null,
    ThrowingGameTilt Tilt = default, bool FromAi = false, ThrowingGameHorizon? Horizon = null);

internal sealed partial class ThrowingGameProjects
{
    internal const string OriginalPerspective = "original";
    private const string PerspectiveKey = "perspectiveImage";
    private const string VariantsKey = "perspectiveVariants";
    private const string PerspectivesDirectory = "world-perspectives";
    private const string PerspectiveFilePattern = @"\A[0-9a-f]{64}\.png\z";

    internal string? GetWorldBasisPath(ThrowingGameProject project) =>
        GetWorldAssetPath(project, PerspectiveKey, PerspectivesDirectory, PerspectiveFilePattern) ?? GetWorldImagePath(project);

    internal string GetPerspectiveVariantPath(ThrowingGameProject project, string id)
    {
        if (!Regex.IsMatch(id, PerspectiveFilePattern) || ReadWorld(project)?[VariantsKey]?[id] is not JsonObject)
            throw new InvalidDataException("Выбранный вариант перспективы отсутствует.");
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
        return WorldImagePath(manifest, PerspectivesDirectory, id);
    }

    internal static string ActivePerspective(ThrowingGameProject project) => ActivePerspective(ReadWorld(project));

    internal static IReadOnlyList<ThrowingGamePerspectiveVariant> PerspectiveVariants(ThrowingGameProject project)
    {
        var list = new List<ThrowingGamePerspectiveVariant> { new(OriginalPerspective, default, false) };
        if (ReadWorld(project)?[VariantsKey] is not JsonObject variants) return list;
        foreach (var (id, node) in variants)
        {
            if (id == OriginalPerspective) continue;
            if (!Regex.IsMatch(id, PerspectiveFilePattern) || node is not JsonObject variant
                || variant["tilt"]?.Deserialize<ThrowingGameTilt>(Json) is not { IsValid: true } tilt
                || tilt.Degrees < 0.05)
                throw new InvalidDataException("Некорректный вариант перспективы.");
            var horizon = variant["horizon"]?.Deserialize<ThrowingGameHorizon>(Json);
            if (horizon is { IsValid: false }) throw new InvalidDataException("Некорректная разметка горизонта.");
            list.Add(new(id, tilt, variant["fromAi"]?.GetValue<bool>() ?? false, horizon));
        }
        return list;
    }

    private static string ActivePerspective(JsonObject? world) => world?[PerspectiveKey]?.GetValue<string>() ?? OriginalPerspective;

    private static void ResetPerspective(JsonObject world)
    {
        world.Remove(PerspectiveKey);
        world.Remove(VariantsKey);
    }

    private static void SelectPerspective(JsonObject world, string manifest, ThrowingGamePerspectiveChange change)
    {
        var variants = world[VariantsKey] as JsonObject ?? new JsonObject();
        if (variants.Parent is null) world[VariantsKey] = variants;
        var selected = change.VariantId;
        if (change.ImagePath is { } path)
        {
            if (selected is not null || !change.Tilt.IsValid || change.Tilt.Degrees < 0.05
                || (change.Tilt.RequiresAi && !change.FromAi) || change.Horizon is { IsValid: false })
                throw new InvalidDataException("Некорректный угол перспективы.");
            selected = StoreWorldImage(manifest, path, PerspectivesDirectory, requiredExtension: ".png");
            variants[selected] ??= new JsonObject
            {
                ["tilt"] = JsonSerializer.SerializeToNode(change.Tilt, Json),
                ["fromAi"] = change.FromAi,
                ["horizon"] = JsonSerializer.SerializeToNode(change.Horizon, Json)
            };
        }
        else if (selected != OriginalPerspective)
        {
            if (selected is null || !Regex.IsMatch(selected, PerspectiveFilePattern) || variants[selected] is not JsonObject)
                throw new InvalidDataException("Выбранный вариант перспективы отсутствует.");
            var existing = WorldImagePath(manifest, PerspectivesDirectory, selected);
            Lopata.Updates.SafeUpdatePath.RejectLinks(existing);
            if (!File.Exists(existing)) throw new FileNotFoundException("Изображение перспективы отсутствует.", existing);
        }

        var current = ActivePerspective(world);
        if (current == selected) return;
        var previous = variants[current] as JsonObject ?? new JsonObject();
        if (previous.Parent is null) variants[current] = previous;
        var restored = variants[selected!] as JsonObject;
        foreach (var key in new[] { LayoutKey, ExpandedImageKey, ExpansionVersionKey })
        {
            previous[key] = world[key]?.DeepClone();
            if (restored?[key] is { } value) world[key] = value.DeepClone();
            else world.Remove(key);
        }

        if (selected == OriginalPerspective) world.Remove(PerspectiveKey);
        else world[PerspectiveKey] = selected;
    }
}
