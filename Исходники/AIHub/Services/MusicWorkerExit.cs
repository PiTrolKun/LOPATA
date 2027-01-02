using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AIHub.Services;

// Call after the process and its redirected streams have completed. Read the
// final code from the original kernel handle, never from a PID lookup.
internal static class MusicWorkerExit
{
    internal static int Read(Process process, string component)
    {
        var handle = process.SafeHandle;
        var wait = WaitForSingleObject(handle, 0);
        if (wait == uint.MaxValue) throw new Win32Exception(Marshal.GetLastWin32Error());
        if (wait != 0) throw new InvalidOperationException("The music worker is still running.");
        if (!GetExitCodeProcess(handle, out var code)) throw new Win32Exception(Marshal.GetLastWin32Error());
        var cached = process.ExitCode;
        OwnedProcessRegistry.Log("music_worker_exit", component, process.Id,
            $"native={code} managed={cached}");
        return code;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle handle, out int code);
}

internal sealed class MusicLyricsWorkerException(int exitCode, bool canRetry)
    : IOException("Lyrics acoustic search failed; see the saved worker log.")
{
    internal int ExitCode { get; } = exitCode;
    internal bool CanRetry { get; } = canRetry;
}
