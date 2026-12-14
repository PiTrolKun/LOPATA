using System.IO;
using System.Text.Json;

namespace AIHub.Services;

public sealed record LlamaRuntimeBundle(string Directory, string Backend, IReadOnlyList<string> LicenseIds)
{
    public string? ComponentId { get; init; }
    public string EngineSetId { get; init; } = NativeRuntimeReleasePolicy.LegacySet;
    public string Version => NativeRuntimeReleasePolicy.LlamaVersion(EngineSetId);
    public string Revision => NativeRuntimeReleasePolicy.LlamaRevision(EngineSetId);
    public string Server => Path.Combine(Directory, "llama-server.exe");
    public string Cli => Path.Combine(Directory, "llama-cli.exe");
}

public sealed record LlamaRuntimeSelection(LlamaRuntimeBundle Bundle, RuntimeDevice? Device)
{
    public int? GpuLayerOverride { get; init; }
    public bool UsesGpu => Device is not null;
    public string DeviceId => Device?.Id ?? "none";
    public int GpuLayers => UsesGpu ? GpuLayerOverride ?? 99 : 0;
}

/// <summary>Each launch captures its own bundle and ordinal. Running processes are never switched by global state.</summary>
public static class LlamaRuntimeSelector
{
    internal static readonly TimeSpan GpuRetryDelay = TimeSpan.FromMilliseconds(500);

    public static IReadOnlyList<LlamaRuntimeBundle> InstalledBundles(string? engineSetId = null)
    {
        var setId = NativeRuntimeReleasePolicy.ValidateSetId(engineSetId ?? EngineSetSelection.ActiveId);
        var manager = new ComponentManager();
        var result = new List<LlamaRuntimeBundle>();
        foreach (var id in new[] { HardwareRuntimeCatalog.LlamaCpuId, HardwareRuntimeCatalog.LlamaVulkanId })
        {
            var entry = ComponentCatalog.Find(id)!;
            var flavor = id == HardwareRuntimeCatalog.LlamaCpuId ? "cpu" : "vulkan";
            var setDirectory = EngineSetSelection.ResolveDirectory(setId, "llama", flavor);
            var folder = NativeRuntimeReleasePolicy.UsesManagedNative(setId) || HardwareRuntimeBundleVerifier.HasCompleteLayout(id, setDirectory)
                ? setDirectory : manager.GetInstallDirectory(entry);
            if (File.Exists(Path.Combine(folder, "llama-server.exe")))
                result.Add(new(folder, flavor == "cpu" ? "CPU" : "Vulkan", NativeRuntimeReleasePolicy.UsesManagedNative(setId)
                    ? [$"runtime.llama-engine-{setId}", "runtime.llama-msvc", .. (flavor == "vulkan" ? new[] { "runtime.llama-vulkan-loader" } : [])]
                    : entry.LicenseIds) { ComponentId = id, EngineSetId = setId });
        }
        return result;
    }

    public static Task<LlamaRuntimeSelection> SelectAsync(long requiredGpuBytes, bool forceCpu, Action<string> log, CancellationToken token) =>
        SelectAsync(InstalledBundles(), requiredGpuBytes, forceCpu, log, token);

    internal static Task<LlamaRuntimeSelection> SelectForAdaptivePlannerAsync(Action<string> log, CancellationToken token) =>
        SelectAsync(InstalledBundles(), 0, false, log, token, retryGpuDiscovery: true);

    internal static Task<LlamaRuntimeSelection> SelectForSetAsync(string engineSetId, long requiredGpuBytes,
        bool forceCpu, Action<string> log, CancellationToken token) =>
        SelectAsync(InstalledBundles(engineSetId), requiredGpuBytes, forceCpu, log, token);

    internal static async Task<LlamaRuntimeSelection> SelectAsync(IReadOnlyList<LlamaRuntimeBundle> bundles,
        long requiredGpuBytes, bool forceCpu, Action<string> log, CancellationToken token,
        long preferredFullGpuBytes = 0, Func<RuntimeDevice, RuntimeDevice?>? sampleDevice = null,
        bool retryGpuDiscovery = false)
    {
        using var auditOperation = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(log);
        ArgumentOutOfRangeException.ThrowIfNegative(requiredGpuBytes);
        var ready = new List<LlamaRuntimeBundle>();
        var candidates = new List<LlamaRuntimeSelection>();
        foreach (var bundle in bundles.Where(bundle => !forceCpu || bundle.Backend == "CPU"))
        {
            token.ThrowIfCancellationRequested();
            await ComponentLicenseGate.EnsureAsync(bundle.LicenseIds, token);
            try
            {
                if (NativeRuntimeReleasePolicy.UsesManagedNative(bundle.EngineSetId))
                    await NativeEngineBundleVerifier.VerifyExecutableAsync("llama", bundle.Backend.ToLowerInvariant(), bundle.Directory, token, bundle.EngineSetId);
                else if (bundle.ComponentId is { } id)
                    await HardwareRuntimeBundleVerifier.VerifyExecutableAsync(id, bundle.Directory, token);
                else
                    await ComponentAudit.RunAsync("llama-runtime-version", bundle.Directory, bundle.EngineSetId + "/" + bundle.Revision,
                        _ => File.Exists(bundle.Server) ? Task.CompletedTask : Task.FromException(new FileNotFoundException("llama-server.exe is missing.")),
                        async cancellation => {
                            var version = await RuntimeDeviceProbe.RunAsync(bundle.Server, "--version", cancellation);
                            if (!NativeRuntimeReleasePolicy.IsLlamaVersion(version, bundle.EngineSetId))
                                throw new InvalidDataException("Runtime version differs from the selected engine set.");
                        }, token, log);
                ready.Add(bundle);
                if (bundle.Backend == "CPU") continue;
                if (retryGpuDiscovery)
                {
                    var detected = await DiscoverGpuAsync(bundle.Backend, requiredGpuBytes,
                        cancellation => RuntimeDeviceProbe.ListDevicesAsync(bundle.Server, cancellation), log, token);
                    if (detected is not null) candidates.Add(new(bundle, detected));
                    continue;
                }
                var inventory = await RuntimeDeviceProbe.RunAsync(bundle.Server, "--list-devices", token);
                var devices = RuntimeDeviceProbe.ParseDevices(inventory);
                if (sampleDevice is null)
                {
                    var device = RuntimeDeviceProbe.ChooseGpu(devices, requiredGpuBytes);
                    if (device is not null) candidates.Add(new(bundle, device));
                }
                else
                    foreach (var device in devices)
                        if (sampleDevice(device) is { } measured && measured.TotalBytes > 0
                            && measured.FreeBytes >= requiredGpuBytes && measured.FreeBytes <= measured.TotalBytes)
                            candidates.Add(new(bundle, measured));
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
            { log($"Runtime {bundle.Backend} unavailable: {error.Message}"); }
        }
        var selected = candidates.OrderByDescending(item => preferredFullGpuBytes > 0 && item.Device!.FreeBytes >= preferredFullGpuBytes)
            .ThenByDescending(item => preferredFullGpuBytes > 0 && item.Device!.TotalBytes >= preferredFullGpuBytes)
            .ThenByDescending(item => item.Device!.FreeBytes)
            .ThenBy(item => item.Bundle.Backend == "CUDA" ? 0 : 1).FirstOrDefault();
        selected ??= ready.FirstOrDefault(bundle => bundle.Backend == "CPU") is { } cpu ? new(cpu, null) : null;
        if (selected is null) throw new IOException("No verified compatible llama.cpp runtime is available. Prepare hardware libraries first.");
        log($"Runtime: {selected.Bundle.Backend}; engineSet={selected.Bundle.EngineSetId}; version={selected.Bundle.Version}; revision={selected.Bundle.Revision}; device={selected.DeviceId}; executable={selected.Bundle.Server}; free={selected.Device?.FreeBytes}");
        return selected;
    }

    internal static async Task<RuntimeDevice?> DiscoverGpuAsync(string backend, long requiredGpuBytes,
        Func<CancellationToken, Task<RuntimeInventory>> probe, Action<string> log, CancellationToken token,
        TimeSpan? retryDelay = null)
    {
        const int attempts = 2;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var inventory = await probe(token);
                var devices = RuntimeDeviceProbe.ParseDevices(inventory.Output);
                var selected = inventory.ExitCode == 0 ? RuntimeDeviceProbe.ChooseGpu(devices, requiredGpuBytes) : null;
                var outcome = inventory.ExitCode != 0 ? "inventory_failed"
                    : selected is not null ? "device_available"
                    : devices.Count == 0 ? "no_device_reported_or_readable" : "insufficient_free_memory";
                log("GPU inventory: " + JsonSerializer.Serialize(new
                {
                    backend, attempt, outcome, inventory.ExitCode, inventory.StandardOutput, inventory.StandardError,
                    devices, selected = selected?.Id
                }));
                if (selected is not null) return selected;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or InvalidDataException
                or TimeoutException or System.ComponentModel.Win32Exception)
            {
                log("GPU inventory: " + JsonSerializer.Serialize(new
                {
                    backend, attempt, outcome = "inventory_failed", error = error.Message
                }));
            }
            if (attempt < attempts) await Task.Delay(retryDelay ?? GpuRetryDelay, token);
        }
        return null;
    }
}
