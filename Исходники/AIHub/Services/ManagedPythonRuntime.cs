using System.IO;
using System.Text.RegularExpressions;
using AIHub.Models;

namespace AIHub.Services;

internal sealed record ManagedPythonSelection(ComponentCatalogEntry Entry, PythonRuntimeProfile Profile,
    string Python, string Device, long FreeBytes, string Reason, long TotalVideoBytes = 0);

internal sealed class ManagedPythonGpuProbeFailedException(IEnumerable<Exception> failures)
    : IOException("The prepared GPU profiles could not be verified; CPU fallback was not selected.", new AggregateException(failures));

/// <summary>Only the first-launch manager installs libraries. Execution selects verified existing profiles.</summary>
internal static partial class ManagedPythonRuntime
{
    private static readonly string[] GpuProfiles = [HardwareRuntimeCatalog.PythonCuda128Id, HardwareRuntimeCatalog.PythonCudaId,
        HardwareRuntimeCatalog.PythonXpuId, HardwareRuntimeCatalog.PythonRocmId];

    [GeneratedRegex(@"\A(auto|cpu|cuda(?::[0-9]{1,2})?|hip(?::[0-9]{1,2})?|xpu(?::[0-9]{1,2})?)\z", RegexOptions.CultureInvariant)]
    private static partial Regex DevicePattern();

    internal static bool HasCpu => new ComponentManager().GetStatus()
        .Any(item => item.Entry.Id == HardwareRuntimeCatalog.PythonCpuId && item.IsAvailable);
    internal static string CpuDirectory => new ComponentManager().GetInstallDirectory(ComponentCatalog.Find(HardwareRuntimeCatalog.PythonCpuId)!);

    internal static async Task<ManagedPythonSelection> ResolveAsync(string requested, CancellationToken token,
        IReadOnlySet<string>? allowedProfiles = null, Action<string>? log = null, bool requireReliableGpuProbe = false,
        bool probeCpuWithTorch = true, bool requireGpu = false, Action? onGpuProbeTimeoutRetry = null,
        Func<PythonRuntimeProfile, string, string, CancellationToken, Task<PythonHardwareSnapshot>>? singleProfileProbe = null)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(log);
        if (!DevicePattern().IsMatch(requested)) throw new ArgumentException("Unknown Python device policy.", nameof(requested));
        var manager = new ComponentManager();
        var statuses = manager.GetStatus();
        var gpu = new List<ManagedPythonSelection>();
        var failures = new List<PythonHardwareProbeException>();
        // Keep only one verified worker alive. Multiple profiles still need independent memory snapshots.
        if (singleProfileProbe is not null && (onGpuProbeTimeoutRetry is not null ||
            statuses.Count(s => s.IsAvailable && GpuProfiles.Contains(s.Entry.Id) &&
                (allowedProfiles is null || allowedProfiles.Contains(s.Entry.Id))) != 1))
            singleProfileProbe = null;
        if (requested != "cpu")
        {
            foreach (var id in GpuProfiles)
            {
                if (allowedProfiles is not null && !allowedProfiles.Contains(id)) continue;
                var profile = HardwareRuntimeCatalog.PythonProfile(id);
                var family = profile == PythonRuntimeProfile.Xpu ? "xpu" : profile == PythonRuntimeProfile.Rocm721 ? "hip" : "cuda";
                if (requested != "auto" && !requested.StartsWith(family, StringComparison.Ordinal)) continue;
                var status = statuses.Single(item => item.Entry.Id == id);
                if (!status.IsAvailable) continue;
                await ComponentLicenseGate.EnsureAsync(status.Entry.LicenseIds, token);
                var directory = manager.GetInstallDirectory(status.Entry);
                // Integrity/license failures must not masquerade as a hardware fallback.
                log?.Invoke("[Prepare] Python profile · " + profile.Flavor());
                var reported = 0;
                await PythonRuntimeBundleVerifier.VerifyAsync(profile, directory, token, (done, total) => {
                    var bucket = done * 20 / total;
                    if (bucket > Volatile.Read(ref reported) && Interlocked.Exchange(ref reported, bucket) < bucket)
                        log?.Invoke($"[Prepare] Python profile · {done}/{total}");
                });
                try
                {
                    var runtimeRequest = family == "hip" && requested.StartsWith("hip", StringComparison.Ordinal)
                        ? "cuda" + requested[3..] : requested;
                    var probe = singleProfileProbe is not null
                        ? await singleProfileProbe(profile, directory, runtimeRequest, token)
                        : await ManagedPythonHardwareProbe.ReadAsync(profile, directory, runtimeRequest, token,
                        onGpuProbeTimeoutRetry is null ? null : () =>
                        {
                            new ComponentEventLog().Write("python_hardware_probe_timeout_retry", new { id });
                            onGpuProbeTimeoutRetry();
                        });
                    if (probe.Device != "cpu") gpu.Add(new(status.Entry, profile, Path.Combine(directory, "python.exe"),
                        probe.Device, probe.FreeBytes, probe.Reason, probe.TotalVideoBytes));
                }
                catch (PythonHardwareProbeException error)
                { failures.Add(error); new ComponentEventLog().Write("python_hardware_probe_failed", new { id, error.Message }); }
            }
        }
        if (SelectGpu(gpu, failures, requireReliableGpuProbe) is { } selected) return selected;
        if (requireGpu) throw new PythonHardwareProbeException("No usable GPU was found in the prepared Python profiles.");
        if (requested is not ("auto" or "cpu")) throw new PythonHardwareProbeException("The requested GPU is unavailable in the prepared Python profiles.");
        var cpu = statuses.Single(item => item.Entry.Id == HardwareRuntimeCatalog.PythonCpuId);
        if (!cpu.IsAvailable) throw new IOException("Prepare Python hardware libraries through the main-window downloader first.");
        await ComponentLicenseGate.EnsureAsync(cpu.Entry.LicenseIds, token);
        var root = manager.GetInstallDirectory(cpu.Entry);
        log?.Invoke("[Prepare] Python profile · cpu");
        await PythonRuntimeBundleVerifier.VerifyCpuAsync(root, token);
        var executable = Path.Combine(root, "python.exe");
        if (!probeCpuWithTorch)
            return new(cpu.Entry, PythonRuntimeProfile.Cpu, executable, "cpu", 0, "Fixed CPU profile");
        var cpuProbe = await ManagedPythonHardwareProbe.ReadAsync(PythonRuntimeProfile.Cpu, root, "cpu", token);
        return new(cpu.Entry, PythonRuntimeProfile.Cpu, executable, "cpu", cpuProbe.FreeBytes,
            requested == "cpu" ? "Requested CPU" : "No compatible prepared GPU; using CPU");
    }

    internal static ManagedPythonSelection? SelectGpu(IReadOnlyList<ManagedPythonSelection> candidates,
        IReadOnlyList<PythonHardwareProbeException> failures, bool requireReliableGpuProbe)
    {
        if (candidates.Count > 0) return candidates.OrderByDescending(item => item.FreeBytes).First();
        // A crashed discovery process is not evidence that the machine has no GPU.
        if (requireReliableGpuProbe && failures.Count > 0) throw new ManagedPythonGpuProbeFailedException(failures);
        return null;
    }

    internal static async Task<IReadOnlyList<PythonGpuSnapshot>> ListGpuDevicesAsync(CancellationToken token)
    {
        var manager = new ComponentManager(); var statuses = manager.GetStatus();
        var result = new List<PythonGpuSnapshot>();
        foreach (var id in GpuProfiles)
        {
            var status = statuses.Single(item => item.Entry.Id == id);
            if (!status.IsAvailable) continue;
            await ComponentLicenseGate.EnsureAsync(status.Entry.LicenseIds, token);
            var profile = HardwareRuntimeCatalog.PythonProfile(id);
            var root = manager.GetInstallDirectory(status.Entry);
            await PythonRuntimeBundleVerifier.VerifyAsync(profile, root, token);
            try
            {
                var probe = await ManagedPythonHardwareProbe.ReadAsync(profile, root, "auto", token);
                foreach (var device in probe.Devices ?? [])
                    result.Add(profile == PythonRuntimeProfile.Rocm721
                        ? device with { Device = "hip" + device.Device[4..] } : device);
            }
            catch (PythonHardwareProbeException error)
            { new ComponentEventLog().Write("python_device_inventory_failed", new { id, error.Message }); }
        }
        return result.GroupBy(row => (row.Device, row.Name)).Select(group => group.MaxBy(row => row.FreeBytes)!).ToArray();
    }
}
