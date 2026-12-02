using System.IO;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    internal string TerrainDirectory(string projectId)
    {
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, projectId);
        var directory = Path.Combine(Path.GetDirectoryName(manifest)!, "terrain");
        SafeUpdatePath.RejectLinks(directory);
        return directory;
    }

    internal static bool ValidateTerrainLayout(ThrowingGameLayout layout) => IsValidWorldLayout(layout);
}
