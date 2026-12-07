using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;
using Lopata.Network;

namespace Lopata.NetworkMonitor;

internal sealed record MonitorPeer(NetworkOwner Owner, NetworkProcessIdentity Identity)
{
    internal static MonitorPeer Read(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out int pid) ||
            !GetNamedPipeClientSessionId(pipe.SafePipeHandle, out int session) || session <= 0)
            throw new UnauthorizedAccessException("The pipe has no local interactive peer.");
        using var process = Process.GetProcessById(pid);
        if (process.SessionId != session || ReadUser(process) is not { } user)
            throw new UnauthorizedAccessException("The pipe peer identity is not available.");
        string? root = FindProductRoot(process.MainModule?.FileName);
        if (root is null) throw new UnauthorizedAccessException("The pipe peer is outside a LOPATA installation.");
        return new(new(user, session, root), new(pid, process.StartTime.ToUniversalTime().Ticks, IncludeChildren: false));
    }

    internal bool TryAdmit(NetworkTrafficLedger ledger, NetworkProcessIdentity identity)
    {
        if (identity.Pid == Identity.Pid)
            return identity.StartedAtUtcTicks == Identity.StartedAtUtcTicks && !identity.IncludeChildren;
        if (identity.Pid <= 0 || identity.StartedAtUtcTicks <= 0) return false;
        try
        {
            using var process = Process.GetProcessById(identity.Pid);
            if (process.SessionId != Owner.Session || process.StartTime.ToUniversalTime().Ticks != identity.StartedAtUtcTicks ||
                !string.Equals(ReadUser(process), Owner.User, StringComparison.Ordinal)) return false;
            var root = FindProductRoot(process.MainModule?.FileName);
            return (!identity.IncludeChildren && string.Equals(root, Owner.InstallRoot, StringComparison.OrdinalIgnoreCase))
                || ledger.IsDescendant(identity.Pid, Identity.Pid, Identity.StartedAtUtcTicks);
        }
        catch (Exception error) when (error is InvalidOperationException or ArgumentException or Win32Exception) { return false; }
    }

    private static string? FindProductRoot(string? path)
    {
        if (path is null || !Path.IsPathFullyQualified(path)) return null;
        var folder = Path.GetDirectoryName(path);
        var name = Path.GetFileName(path);
        if (name.Equals("AIHub.exe", StringComparison.OrdinalIgnoreCase)) return folder?.ToUpperInvariant();
        if (name.Equals("LopataIsland.exe", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFileName(folder), "NabyScape", StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(folder)?.ToUpperInvariant();
        if (name.Equals("LOPATA.Updater.exe", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(Path.GetFileName(folder), "Updater", StringComparison.OrdinalIgnoreCase))
            return Path.GetDirectoryName(folder)?.ToUpperInvariant();
        return null;
    }

    private static string? ReadUser(Process process)
    {
        const uint tokenQuery = 8;
        if (!OpenProcessToken(process.SafeHandle, tokenQuery, out var token)) return null;
        using (token)
        using (var identity = new WindowsIdentity(token.DangerousGetHandle()))
            return identity.User?.Value;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out int session);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);
}
