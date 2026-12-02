using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string StandPlacementsKey = "standPlacements";
    private const string SideStandPlacementsKey = "sideStandPlacements";

    internal static ThrowingGameStandPart[] ReadStandPlacements(ThrowingGameProject project, bool side = false)
    {
        if (project.Scene[side ? SideStandPlacementsKey : StandPlacementsKey] is not { } settings) return [];
        return settings.Deserialize<ThrowingGameStandPart[]>(Json) is { } placements && ThrowingGameStandPart.AreValid(placements)
            ? placements : throw new InvalidDataException("ThrowingGames.IntegratedStand.InvalidPlacements");
    }

    internal ThrowingGameProject SaveStandPlacements(ThrowingGameProject project, ThrowingGameStandPart[] placements, bool side = false)
    {
        if (!ThrowingGameStandPart.AreValid(placements))
            throw new InvalidDataException("ThrowingGames.IntegratedStand.InvalidPlacements");
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
        using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProject-" + project.Id);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("Проект занят.");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }
        try
        {
            var current = ReadProject(project.Id, manifest);
            var partIds = ReadParts(current).Select(part => part.Id).ToHashSet();
            if (placements.Any(item => !partIds.Contains(item.PartId)))
                throw new InvalidDataException("ThrowingGames.IntegratedStand.InvalidPlacements");
            var updated = current with { Scene = (JsonObject)current.Scene.DeepClone() };
            var key = side ? SideStandPlacementsKey : StandPlacementsKey;
            if (placements.Length == 0) updated.Scene.Remove(key);
            else updated.Scene[key] = JsonSerializer.SerializeToNode(placements, Json);
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally { mutex.ReleaseMutex(); }
    }
}
