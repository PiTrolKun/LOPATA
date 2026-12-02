using System.IO;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private string SideRepairPath(ThrowingGameProject project, string fingerprint, ThrowingGameSideRepairLayer layer)
    {
        if (fingerprint is not { Length: 64 } || !fingerprint.All(Uri.IsHexDigit) || !Enum.IsDefined(layer))
            throw new InvalidDataException("Generation.InvalidInput");
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
        var path = Path.Combine(Path.GetDirectoryName(manifest)!, "side-repairs", fingerprint + "-" + (int)layer + ".png");
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    internal ThrowingGameSideRepairs ReadSideRepairs(ThrowingGameProject project, string fingerprint)
    {
        var middle = SideRepairPath(project, fingerprint, ThrowingGameSideRepairLayer.Middle);
        var back = SideRepairPath(project, fingerprint, ThrowingGameSideRepairLayer.Background);
        return new(File.Exists(middle) ? middle : null, File.Exists(back) ? back : null);
    }

    internal string SaveSideRepair(ThrowingGameProject project, ThrowingGameSideRepairResult result)
    {
        var path = SideRepairPath(project, result.Fingerprint, result.Layer);
        using var input = OpenCollisionDocument(result.Path) ?? throw new FileNotFoundException();
        if (input.Length is <= 0 or > 16 * 1024 * 1024) throw new InvalidDataException("Generation.InvalidImage");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAtomic(path, input.CopyTo, overwrite: true);
        return path;
    }
}
