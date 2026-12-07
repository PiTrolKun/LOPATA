using System.Globalization;
using System.IO;

namespace AIHub.Services;

internal enum WorkspaceCapacityLimit { Disk, Address, Total }

internal sealed class WorkspaceCapacityException(WorkspaceCapacityLimit limit, string path, long required, double available)
    : IOException(FormattableString.Invariant(
        $"Workspace storage limit ({limit}) at {path}: {required} bytes required, {available:0} bytes available."))
{
    private const string DiskStatus = "Storage.Capacity.DiskStatus";
    private const string AddressStatus = "Storage.Capacity.AddressStatus";
    private const string TotalStatus = "Storage.Capacity.TotalStatus";

    internal string StatusKey => limit switch
    {
        WorkspaceCapacityLimit.Address => AddressStatus,
        WorkspaceCapacityLimit.Total => TotalStatus,
        _ => DiskStatus
    };

    internal string Localize(Func<string, string> localize)
    {
        var key = limit switch
        {
            WorkspaceCapacityLimit.Address => "Storage.Capacity.Address",
            WorkspaceCapacityLimit.Total => "Storage.Capacity.Total",
            _ => "Storage.Capacity.Disk"
        };
        const double bytesPerGiB = 1024d * 1024 * 1024;
        return string.Format(CultureInfo.CurrentCulture, localize(key), path, required / bytesPerGiB, available / bytesPerGiB);
    }

    internal static bool IsStatusKey(string? key) => key is DiskStatus or AddressStatus or TotalStatus;

    internal static WorkspaceCapacityException? Find(Exception error)
    {
        for (Exception? current = error; current is not null; current = current.InnerException)
            if (current is WorkspaceCapacityException capacity) return capacity;
        return null;
    }
}
