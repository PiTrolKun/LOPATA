using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AIHub.Services;

internal sealed class WindowsProcessJob : IDisposable
{
    private readonly SafeJobHandle _handle;
    public WindowsProcessJob(int? cpuMaxPercent = null)
    {
        if (cpuMaxPercent is < 1 or > 100) throw new ArgumentOutOfRangeException(nameof(cpuMaxPercent));
        _handle = CreateJobObject(IntPtr.Zero, null);
        if (_handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var limits = new ExtendedLimits { Basic = new BasicLimits { Flags = 0x2000 } }; // KILL_ON_JOB_CLOSE
        if (!SetInformationJobObject(_handle, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>()))
        { var error = Marshal.GetLastWin32Error(); _handle.Dispose(); throw new Win32Exception(error); }
        if (cpuMaxPercent is { } percent)
        {
            var rate = new CpuRateControl { Flags = 0x1 | 0x4, Rate = (uint)percent * 100 };
            if (!SetCpuRate(_handle, 15, ref rate, (uint)Marshal.SizeOf<CpuRateControl>()))
            { var error = Marshal.GetLastWin32Error(); _handle.Dispose(); throw new Win32Exception(error); }
        }
    }
    public void Assign(Process process) => Assign(process.Handle);
    public void Assign(IntPtr process)
    {
        if (!AssignProcessToJobObject(_handle, process)) throw new Win32Exception(Marshal.GetLastWin32Error());
    }
    public void Dispose() => _handle.Dispose();

    internal bool HasActiveProcesses() =>
        QueryInformationJobObject(_handle, 1, out var result, (uint)Marshal.SizeOf<Accounting>(), IntPtr.Zero)
            ? result.ActiveProcesses != 0 : throw new Win32Exception(Marshal.GetLastWin32Error());

    internal TimeSpan? AccountedCpuTime() =>
        QueryInformationJobObject(_handle, 1, out var accounting, (uint)Marshal.SizeOf<Accounting>(), IntPtr.Zero)
        ? TimeSpan.FromTicks(accounting.TotalUserTime + accounting.TotalKernelTime) : null;

    internal void CollectProcessIds(HashSet<int> destination)
    {
        const int BasicProcessIdList = 3;
        const int MoreData = 234;
        var capacity = 32;
        while (capacity <= 4096)
        {
            var size = 8 + capacity * IntPtr.Size;
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                if (QueryProcessIdList(_handle, BasicProcessIdList, buffer, (uint)size, IntPtr.Zero))
                {
                    var count = Math.Min(capacity, Marshal.ReadInt32(buffer, 4));
                    for (var index = 0; index < count; index++)
                    {
                        var pid = Marshal.ReadIntPtr(buffer, 8 + index * IntPtr.Size).ToInt64();
                        if (pid is > 0 and <= int.MaxValue) destination.Add((int)pid);
                    }
                    return;
                }
                if (Marshal.GetLastWin32Error() != MoreData) return;
                capacity *= 2;
            }
            finally { Marshal.FreeHGlobal(buffer); }
        }
    }
    // Only called after a successful wait on the pinned root process. A busy
    // accounting counter alone is not evidence that a child is still alive.
    internal async Task RetireDescendantsAsync(int rootId, Action retiring)
    {
        var ids = new HashSet<int>();
        var started = Stopwatch.StartNew();
        do
        {
            await Task.Delay(25).ConfigureAwait(false);
            if (!HasActiveProcesses()) return;
            ids.Clear();
            CollectProcessIds(ids);
            if (ids.Any(id => id != rootId))
            {
                retiring();
                await TerminateAndWaitAsync().ConfigureAwait(false);
                return;
            }
        } while (started.Elapsed < TimeSpan.FromSeconds(10));
        throw new TimeoutException("Background.Stop.WorkerActive");
    }

    public async Task TerminateAndWaitAsync()
    {
        // Keep the Job handle alive while the registry observes the root's exit.
        var held = false;
        _handle.DangerousAddRef(ref held);
        try {
            var handle = _handle.DangerousGetHandle();
            if (!TerminateJobObject(handle, 1)) throw new Win32Exception(Marshal.GetLastWin32Error());
            var started = Stopwatch.GetTimestamp();
            while (true) {
                if (!QueryInformationJobObject(handle, 1, out var accounting, (uint)Marshal.SizeOf<Accounting>(), IntPtr.Zero))
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                if (accounting.ActiveProcesses == 0) return;
                if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(10)) throw new TimeoutException("Background.Stop.WorkerActive");
                await Task.Delay(20).ConfigureAwait(false);
            }
        } finally { if (held) _handle.DangerousRelease(); }
    }
    [StructLayout(LayoutKind.Sequential)] private struct Accounting
    {
        public long TotalUserTime, TotalKernelTime, PeriodUserTime, PeriodKernelTime;
        public uint PageFaults, TotalProcesses, ActiveProcesses, TerminatedProcesses;
    }

    [StructLayout(LayoutKind.Sequential)] private struct BasicLimits
    {
        public long PerProcessTime, PerJobTime;
        public uint Flags;
        public UIntPtr MinimumWorkingSet, MaximumWorkingSet;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)] private struct CpuRateControl { public uint Flags, Rate; }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimits
    {
        public BasicLimits Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemory, JobMemory, PeakProcessMemory, PeakJobMemory;
    }
    private sealed class SafeJobHandle : SafeHandleZeroOrMinusOneIsInvalid
    {
        public SafeJobHandle() : base(true) { }
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeJobHandle CreateJobObject(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(SafeJobHandle job, int infoClass, ref ExtendedLimits limits, uint size);
    [DllImport("kernel32.dll", EntryPoint = "SetInformationJobObject", SetLastError = true)]
    private static extern bool SetCpuRate(SafeJobHandle job, int infoClass, ref CpuRateControl limits, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(SafeJobHandle job, IntPtr process);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryInformationJobObject(IntPtr job, int infoClass, out Accounting info, uint length, IntPtr returnedLength);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool QueryInformationJobObject(SafeJobHandle job, int infoClass, out Accounting info, uint length, IntPtr returnedLength);
    [DllImport("kernel32.dll", EntryPoint = "QueryInformationJobObject", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryProcessIdList(SafeJobHandle job, int infoClass, IntPtr info, uint length, IntPtr returnedLength);
}
