using System.IO;

namespace AIHub.Models;

public enum ResultKind { Music, Video, Images, Documents, Code, ThreeD }

public sealed class StorageSettings
{
    public StorageCategorySettings Models { get; set; } = new();

    public StorageCategorySettings Results { get; set; } = new();

    public Dictionary<ResultKind, string> ResultFolders { get; set; } = [];

    public string? ResultFolder(ResultKind kind)
    {
        if (ResultFolders.TryGetValue(kind, out var path) && Path.IsPathFullyQualified(path)) return path;
        return Results.Locations.Select(location => location.Path).FirstOrDefault(Path.IsPathFullyQualified);
    }
}
