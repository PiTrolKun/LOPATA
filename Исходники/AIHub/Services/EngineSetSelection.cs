using System.IO;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Lopata.Updates;

namespace AIHub.Services;

/// <summary>One process-wide selection. Each operation must capture ActiveId once before resolving its files.</summary>
public static class EngineSetSelection
{
    private sealed record Choice(string Active, string Recommended);
    internal static string StatePath => Path.Combine(AppDataPaths.BaseDirectory, "engine-sets.json");
    // A standalone worker can read the choice before WPF starts. Never infer it from installed folders.
    private static readonly Lazy<Choice> Startup = new(() =>
    {
        var catalog = EngineSetCatalog.ReadBundled();
        return new(ReadChoice(StatePath, catalog).ActiveId, catalog.RecommendedId);
    });
    private static Choice? _published;
    private static readonly ConcurrentDictionary<string, string> VerifiedDirectories = new(StringComparer.Ordinal);
    public static string ActiveId => (Volatile.Read(ref _published) ?? Startup.Value).Active;
    public static string RecommendedId => (Volatile.Read(ref _published) ?? Startup.Value).Recommended;

    internal static EngineSetState ReadChoice(string path, EngineSetCatalog catalog)
    {
        if (!File.Exists(path)) return new(catalog.RecommendedId);
        SafeUpdatePath.RejectLinks(path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (file.Length > 64 * 1024) throw new InvalidDataException("Invalid engine selection state.");
        var state = JsonSerializer.Deserialize<EngineSetState>(file, EngineSetCatalog.JsonOptions)
            ?? throw new InvalidDataException("Missing engine selection state.");
        if (!catalog.Sets.Any(s => s.Id == state.ActiveId)) throw new InvalidDataException("Unknown engine set: " + state.ActiveId);
        return state;
    }
    internal static void RegisterDirectory(string setId, string path) => VerifiedDirectories[setId] = Path.GetFullPath(path);
    internal static void Publish(string activeId, string recommendedId)
    {
        ValidateId(activeId); ValidateId(recommendedId);
        Volatile.Write(ref _published, new Choice(activeId, recommendedId));
    }
    public static string ResolveDirectory(string setId, string family, string flavor)
    {
        ValidateId(setId);
        if (!Regex.IsMatch(family ?? "", "^[a-z][a-z0-9-]{0,30}$")
            || !Regex.IsMatch(flavor ?? "", "^[a-z][a-z0-9-]{0,30}$"))
            throw new InvalidDataException("Invalid engine component identifier.");
        var optional = SafeUpdatePath.Resolve(Path.Combine(AppDataPaths.RuntimeDirectory, "EngineSets"), setId);
        var bundled = SafeUpdatePath.Resolve(Path.Combine(AppContext.BaseDirectory, "EngineSets"), setId);
        var root = VerifiedDirectories.TryGetValue(setId, out var verified) && Directory.Exists(verified)
            ? verified : Directory.Exists(optional) ? optional : bundled;
        return SafeUpdatePath.Resolve(root, family + "/" + flavor);
    }
    internal static void ValidateId(string id)
    {
        if (!Regex.IsMatch(id ?? "", "^[0-9]{3}$") || id == "000")
            throw new InvalidDataException("Invalid engine set identifier.");
    }
}
