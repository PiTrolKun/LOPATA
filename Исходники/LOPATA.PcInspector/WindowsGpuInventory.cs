using System.Runtime.InteropServices;

namespace Lopata.PcInspector;

internal sealed record GpuIdentity(string Name, string Adapter, long CapacityBytes, uint LuidLow = 0, int LuidHigh = 0);

internal static class WindowsGpuInventory
{
    internal static GpuIdentity[] Read()
    {
        var iid = new Guid("770aae78-f26f-4dba-a829-253c83d1b387");
        var result = new List<GpuIdentity>();
        if (CreateDXGIFactory1(ref iid, out var factory) < 0) return [];
        try
        {
            var enumerate = Method<EnumAdapter>(factory, 12);
            for (uint index = 0; index < 64; index++)
            {
                if (enumerate(factory, index, out var adapter) < 0) break;
                try
                {
                    if (Method<GetDescription>(adapter, 8)(adapter, out var desc) < 0) continue;
                    var bytes = desc.DedicatedVideoMemory.ToUInt64();
                    if (bytes <= long.MaxValue)
                        result.Add(new GpuIdentity(desc.Description.Trim(),
                            $"luid_0x{unchecked((uint)desc.LuidHigh):x8}_0x{desc.LuidLow:x8}", (long)bytes, desc.LuidLow, desc.LuidHigh));
                }
                finally { Marshal.Release(adapter); }
            }
        }
        finally { Marshal.Release(factory); }
        return result.ToArray();
    }

    internal static double? ReadTemperature(GpuIdentity identity)
    {
        const uint AdapterPerfData = 62;
        var adapter = new OpenAdapter { Low = identity.LuidLow, High = identity.LuidHigh };
        if (D3DKMTOpenAdapterFromLuid(ref adapter) != 0) return null;
        var size = Marshal.SizeOf<PerformanceData>();
        var buffer = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(new PerformanceData(), buffer, false);
            var query = new QueryAdapter { Handle = adapter.Handle, Type = AdapterPerfData, Data = buffer, Size = (uint)size };
            if (D3DKMTQueryAdapterInfo(ref query) != 0) return null;
            var temperature = Marshal.PtrToStructure<PerformanceData>(buffer).Temperature;
            return temperature is > 0 and <= 1500 ? temperature / 10d : null;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            _ = D3DKMTCloseAdapter(ref adapter.Handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct OpenAdapter { public uint Low; public int High; public uint Handle; }
    [StructLayout(LayoutKind.Sequential)] private struct QueryAdapter { public uint Handle, Type; public nint Data; public uint Size; }
    [StructLayout(LayoutKind.Sequential)] private struct PerformanceData
    {
        public uint PhysicalAdapter;
        public ulong MemoryFrequency, MaxMemoryFrequency, MaxMemoryFrequencyOverclock, MemoryBandwidth, PcieBandwidth;
        public uint FanRpm, Power, Temperature;
        public byte PowerStateOverride;
    }

    [DllImport("gdi32.dll")] private static extern int D3DKMTOpenAdapterFromLuid(ref OpenAdapter adapter);
    [DllImport("gdi32.dll")] private static extern int D3DKMTQueryAdapterInfo(ref QueryAdapter query);
    [DllImport("gdi32.dll")] private static extern int D3DKMTCloseAdapter(ref uint handle);

    private static T Method<T>(nint obj, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(obj), slot * IntPtr.Size));

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint Vendor, Device, Subsystem, Revision;
        public UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int EnumAdapter(nint factory, uint index, out nint adapter);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int GetDescription(nint adapter, out AdapterDescription description);
    [DllImport("dxgi.dll")] private static extern int CreateDXGIFactory1(ref Guid iid, out nint factory);
}
