using System.IO;

namespace AIHub.Services.LiteraryImport;

public static class ImportDisk
{
    public static void Require(string folder, long bytes)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(folder))!;
        if (new DriveInfo(root).AvailableFreeSpace < checked(bytes + 64L * 1024 * 1024))
            throw new IOException("Literary.Import.DiskFull");
    }
}
