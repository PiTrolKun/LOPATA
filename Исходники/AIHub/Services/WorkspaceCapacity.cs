using System.IO;
using AIHub.Models;
using Lopata.Updates;

namespace AIHub.Services;

internal static class WorkspaceCapacity
{
    private sealed record Reservation(string Folder, long Bytes);
    private sealed class Lease(FileStream stream) : IDisposable
    {
        public void Dispose()
        {
            var path = stream.Name;
            stream.Dispose();
            try { File.Delete(path); }
            catch (IOException) { /* Reclaimed by the next reservation. */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal static IDisposable Reserve(string profile, StorageCategorySettings settings, string folder, long bytes, bool temporary)
    {
        if (bytes < 0) throw new ArgumentOutOfRangeException(nameof(bytes));
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var directory = Path.Combine(profile, "StorageReservations");
        SafeUpdatePath.RejectLinks(directory);
        Directory.CreateDirectory(directory);
        using var mutex = new Mutex(false, "Local\\LOPATA-Storage-" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(profile.ToUpperInvariant())))[..24]);
        try { if (!mutex.WaitOne(TimeSpan.FromSeconds(20))) throw new IOException("Storage catalogue is busy."); }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }
        try
        {
            var active = new List<Reservation>();
            foreach (var path in Directory.EnumerateFiles(directory, "*.reservation"))
            {
                SafeUpdatePath.RejectLinks(path);
                try
                {
                    using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) { }
                    File.Delete(path);
                }
                catch (FileNotFoundException) { }
                catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33)
                {
                    try
                    {
                        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                        var reservation = System.Text.Json.JsonSerializer.Deserialize<Reservation>(stream);
                        if (reservation is not null) active.Add(reservation);
                    }
                    catch (FileNotFoundException) { }
                }
            }
            Check(folder, bytes, active);
            var file = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".reservation");
            using (var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                System.Text.Json.JsonSerializer.Serialize(output, new Reservation(folder, bytes));
            return new Lease(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read));
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void Check(string folder, long bytes, List<Reservation> active)
    {
        var drive = Path.GetPathRoot(folder)!;
        const long slack = 16L * 1024 * 1024;
        var disk = new DriveInfo(drive);
        var needed = checked(bytes + slack + active.Where(item =>
            string.Equals(Path.GetPathRoot(item.Folder), drive, StringComparison.OrdinalIgnoreCase)).Sum(item => item.Bytes));
        if (!disk.IsReady) throw new IOException("Storage directory is unavailable: " + folder);
        var available = disk.AvailableFreeSpace;
        if (available < needed)
            throw new WorkspaceCapacityException(WorkspaceCapacityLimit.Disk, drive, needed, available);

    }
}
