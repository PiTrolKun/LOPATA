using System.IO;
using AIHub.Models;
using Physical = AIHub.Services.LiteraryRamReservePolicy.Physical;

namespace AIHub.Services;

/// <summary>One image and a bounded reply. Never applied to chats, layer analysis or the screenplay.</summary>
internal sealed class SongClipReferenceMemory(Func<Physical>? read = null)
{
    private const int Minimum = LetItOutContextPolicy.Minimum;
    private readonly Func<Physical> _read = read ?? LiteraryRamReservePolicy.ReadPhysical;
    internal bool DirectCpu { get; private set; }

    private Physical Measure(string stage)
    {
        try
        {
            var memory = _read();
            if (memory.Total > 0 && memory.Available >= 0 && memory.Available <= memory.Total) return memory;
        }
        catch (IOException) { }
        Log($"stage={stage}; ram=unknown");
        throw new LetItOutMemoryException("SongClip.DirRef.MemoryUnknown");
    }

    internal (LetItOutMemoryPlan Plan, int Context) Place(LiteraryModelMemoryMetadata metadata,
        LetItOutMemoryPolicy policy, RuntimeDevice? device, int minimumExperts, string engine)
    {
        DirectCpu = false;
        var ram = Measure("plan");
        var minimum = policy.Choose(device, minimumExperts);
        try
        {
            return LetItOutContextPolicy.Place(metadata, policy, device, bytes => ram.For(bytes).Allowed, minimumExperts);
        }
        catch (LetItOutMemoryException error) when (error.Message == "LetItOut.RamRequired")
        {
            Trace("plan-rejected", engine, device, policy, minimum, Minimum, ram);
            // Test installed capacity before considering the smaller working set. A temporarily busy
            // GPU or a failed GPU load is not evidence that the normal plan can never fit.
            var best = policy.Choose(device is null ? null : device with { FreeBytes = device.TotalBytes });
            if (minimumExperts != 0 || ram.For(best.HostBytes).RequiredBytes <= ram.Total
                || policy.ExtraHostBytes <= 0 || policy.FileBytes != LetItOutModel.TotalBytes)
                throw Refused(ram.For(minimum.HostBytes));
        }

        // Pinned llama CPU, --load-mode none --no-repack. No mapped copy, no repacked
        // expert copy and no GPU host allocation. Keep all KV, projector and system reserves.
        DirectCpu = true;
        var direct = new LetItOutMemoryPlan("Cpu", 0, 0,
            checked(policy.FileBytes + policy.KvBytes + policy.ExtraHostBytes));
        var decision = ram.For(direct.HostBytes);
        Trace(decision.Allowed ? "cpu-plan" : "cpu-rejected", engine, device, policy, direct, Minimum, ram);
        if (!decision.Allowed) throw Refused(decision);
        return (direct, Minimum);
    }

    internal void Recheck(LetItOutMemoryPolicy policy, LetItOutMemoryPlan plan, int context,
        RuntimeDevice? device, string engine)
    {
        var ram = Measure("before-start");
        var decision = ram.For(plan.HostBytes);
        Trace(decision.Allowed ? "before-start" : "recheck-rejected", engine, device, policy, plan, context, ram);
        if (!decision.Allowed) throw Refused(decision);
    }

    internal void CheckReserve()
    {
        // Weights already allocated by the process must not be charged again.
        var ram = Measure("running");
        var reserve = LiteraryRamReservePolicy.SystemReserve(ram.Total);
        if (ram.Available >= reserve) return;
        Log($"stage=running; ramFree={ram.Available}; ramReserve={reserve}; deficit={reserve - ram.Available}");
        throw new LetItOutMemoryException("SongClip.DirRef.MemoryChanged");
    }

    private static LetItOutMemoryException Refused(LiteraryRamReservePolicy.Decision d) =>
        new("LetItOut.RamRequired") { RequiredBytes = d.RequiredBytes, AvailableBytes = d.AvailableBytes };

    internal static void Log(string detail) =>
        OwnedProcessRegistry.Log("song_clip_reference_memory", "SongClip", detail: detail);

    private void Trace(string stage, string engine, RuntimeDevice? device, LetItOutMemoryPolicy policy,
        LetItOutMemoryPlan plan, int context, Physical ram)
    {
        var host = ram.For(plan.HostBytes);
        var gpu = plan.Mode == "Cpu" ? 0 : plan.GpuBytes + LetItOutMemoryPolicy.VramReserve;
        var minimumGpu = policy.FullGpuRequired - policy.ExpertLayers.Sum();
        long? minimumGap = device is null ? null : Math.Max(0, minimumGpu - device.FreeBytes);
        var layers = plan.Mode == "Cpu" ? policy.ExpertLayers.Count : plan.CpuMoeLayers;
        var experts = policy.ExpertLayers.Take(layers).Sum();
        var extraWeights = DirectCpu ? 0 : plan.Mode == "Cpu" ? policy.FileBytes : experts;
        var kv = plan.HostBytes - policy.ExtraHostBytes - policy.FileBytes - extraWeights;
        Log($"stage={stage}; engine={engine}; mode={plan.Mode}; directCpu={DirectCpu}; context={context}; " +
            $"file={policy.FileBytes}; cpuLayers={layers}; cpuExperts={experts}; extraWeights={extraWeights}; " +
            $"kv={kv}; projectorHost={policy.ExtraHostBytes}; hostBuffers={LiteraryRamReservePolicy.HostBuffers}; " +
            $"ramTotal={ram.Total}; ramFree={ram.Available}; ramReserve={host.SafetyReserveBytes}; " +
            $"ramRequired={host.RequiredBytes}; ramDeficit={Math.Max(0, host.RequiredBytes - ram.Available)}; " +
            $"device={device?.Id ?? "none"}; vramTotal={device?.TotalBytes}; vramFree={device?.FreeBytes}; " +
            $"minHybridVram={minimumGpu}; minHybridDeficit={minimumGap}; " +
            $"gpuCompute={LetItOutMemoryPolicy.ComputeAllowance}; visionGpu={policy.ExtraGpuBytes}; " +
            $"vramReserve={LetItOutMemoryPolicy.VramReserve}; vramRequired={gpu}; vramDeficit={Math.Max(0, gpu - (device?.FreeBytes ?? 0))}");
    }
}
