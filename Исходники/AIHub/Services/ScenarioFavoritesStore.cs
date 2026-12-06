using System.IO;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services;

internal sealed class ScenarioFavoritesStore(string path)
{
    internal static ScenarioFavoritesStore ForCurrentUser() =>
        new(Path.Combine(AppDataPaths.BaseDirectory, "scenario-favorites.json"));

    internal string[] Load()
    {
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path)) return [];

        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var ids = JsonSerializer.Deserialize<string[]>(input) ?? [];
        return ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToArray();
    }

    internal string[] SetFavorite(string scenarioId, bool favorite)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var lockPath = path + ".lock";
        SafeUpdatePath.RejectLinks(lockPath);
        using var lease = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var ids = Load();
        if (ids.Contains(scenarioId, StringComparer.Ordinal) == favorite) return ids;

        string[] updated = favorite ? [.. ids, scenarioId] : ids.Where(id => id != scenarioId).ToArray();
        RagBookPreparation.AtomicJson(path, updated);
        return updated;
    }
}
