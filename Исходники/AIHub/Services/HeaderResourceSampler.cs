using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Lopata.PcInspector;
using Microsoft.CSharp.RuntimeBinder;

namespace AIHub.Services;

internal sealed record HeaderDiskUsage(string Drive, long? UsedBytes, long? TotalBytes);
internal sealed record HeaderResourceSample(double? SystemCpu, double? OwnCpu, double? SystemGpu, double? OwnGpu,
    double? SystemRam, double? OwnRam, double? CpuTemperature, double? GpuTemperature,
    double? ReceiveRate, double? SendRate, bool NetworkComplete, HeaderDiskUsage[] Disks);

internal sealed class HeaderResourceSampler : IDisposable
{
    private readonly WindowsInspectorTelemetry _hardware = new();
    private readonly HeaderNetworkUsage _network = new();
    private Dictionary<int, ProcessSample> _previous = [];
    private DateTimeOffset _sensorsAt;
    private long _lastSampleAt;
    private (long Received, long Sent, long ModelBytes, bool Complete) _lastNetwork;
    private double? _cpuTemperature;
    private double? _gpuTemperature;
    private HeaderDiskUsage[] _disks = [];
    private string[] _roots = [];

    private sealed record ProcessSample(DateTime Started, TimeSpan Cpu, long WorkingSet);

    internal static string[] DiskRoots(IEnumerable<string> paths) => paths
        .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
        .Select(Path.GetPathRoot).OfType<string>()
        .Where(root => root.Length == 3 && root[1] == ':')
        .Distinct(StringComparer.OrdinalIgnoreCase).Select(root => root.ToUpperInvariant()).ToArray();

    internal static long OccupiedBytes(long capacity, long free) => Math.Clamp(capacity - free, 0, capacity);

    internal async Task<HeaderResourceSample> ReadAsync(string[] paths)
    {
        var now = DateTimeOffset.UtcNow;
        var ticks = Stopwatch.GetTimestamp();
        var interval = _lastSampleAt == 0 ? 0 : Stopwatch.GetElapsedTime(_lastSampleAt, ticks).TotalSeconds;
        _lastSampleAt = ticks;
        var processes = ReadProcesses();
        _network.UpdateProcesses(processes.ToDictionary(pair => pair.Key, pair => pair.Value.Started));
        var frame = _hardware.Read(now, processes.Keys.ToHashSet());
        var cpuTicks = processes.Sum(pair => _previous.TryGetValue(pair.Key, out var old) && old.Started == pair.Value.Started
            ? Math.Max(0, (pair.Value.Cpu - old.Cpu).TotalSeconds) : 0);
        _previous = processes;

        var roots = DiskRoots(paths);
        var refreshSensors = now - _sensorsAt >= TimeSpan.FromSeconds(6);
        if (refreshSensors || !roots.SequenceEqual(_roots))
        {
            _roots = roots;
            _disks = roots.Select(ReadDisk).ToArray();
        }
        if (refreshSensors)
        {
            _sensorsAt = now;
            _gpuTemperature = _hardware.ReadGpuTemperature();
            _cpuTemperature = await InstalledCpuTemperatureSource.ReadAsync().ConfigureAwait(false)
                ?? ReadCpuTemperature()
                ?? await StreamDockCpuTemperatureSource.ReadAsync().ConfigureAwait(false);
        }

        var network = _network.Counters();
        double? receive = null;
        double? send = null;
        if (interval > 0 && network.Complete && _lastNetwork.Complete)
        {
            receive = (network.Received - _lastNetwork.Received) / interval;
            send = (network.Sent - _lastNetwork.Sent) / interval;
        }
        if (interval > 0 && !network.Complete && network.ModelBytes > _lastNetwork.ModelBytes)
            receive = (network.ModelBytes - _lastNetwork.ModelBytes) / interval;
        _lastNetwork = network;

        var sample = frame.Sample;
        var systemRam = sample.TotalRamBytes is > 0 && sample.AvailableRamBytes is { } available
            ? Percent(sample.TotalRamBytes.Value - available, sample.TotalRamBytes.Value) : null;
        var ownRam = sample.TotalRamBytes is > 0 ? Percent(processes.Values.Sum(item => (double)item.WorkingSet), sample.TotalRamBytes.Value) : null;
        return new(sample.CpuPercent, Percent(cpuTicks, interval * Environment.ProcessorCount),
            sample.Gpus.Select(gpu => gpu.UtilizationPercent).DefaultIfEmpty().Max(), frame.OwnedGpuLoad, systemRam, ownRam,
            _cpuTemperature, _gpuTemperature, receive, send, network.Complete, _disks);
    }

    private static double? Percent(double value, double total) => total > 0 ? Math.Clamp(100 * value / total, 0, 100) : null;

    private static Dictionary<int, ProcessSample> ReadProcesses()
    {
        var result = new Dictionary<int, ProcessSample>();
        foreach (var pid in OwnedProcessRegistry.Shared.GetResourceProcessIds())
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                result.Add(pid, new(process.StartTime.ToUniversalTime(), process.TotalProcessorTime, process.WorkingSet64));
            }
            catch (Exception error) when (error is InvalidOperationException or ArgumentException or Win32Exception) { }
        }
        return result;
    }

    private static HeaderDiskUsage ReadDisk(string root)
    {
        var letter = root.TrimEnd('\\', '/');
        try
        {
            var drive = new DriveInfo(root);
            if (drive.IsReady)
            {
                var capacity = drive.TotalSize;
                return new(letter, OccupiedBytes(capacity, drive.TotalFreeSpace), capacity);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new(letter, null, null);
    }

    private static double? ReadCpuTemperature()
    {
        var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
        if (locatorType is null) return null;
        object? locator = null, service = null, rows = null;
        try
        {
            locator = Activator.CreateInstance(locatorType);
            service = ((dynamic)locator!).ConnectServer(".", @"root\wmi");
            rows = ((dynamic)service!).ExecQuery(
                "SELECT InstanceName, CurrentTemperature FROM MSAcpi_ThermalZoneTemperature WHERE Active = TRUE");
            double? hottest = null;
            foreach (object row in (dynamic)rows!)
            {
                try
                {
                    var name = (string)((dynamic)row).InstanceName;
                    if (!name.Contains("CPU", StringComparison.OrdinalIgnoreCase)
                        && !name.Contains("Processor", StringComparison.OrdinalIgnoreCase)) continue;
                    var celsius = Convert.ToDouble(((dynamic)row).CurrentTemperature) / 10 - 273.15;
                    if (celsius is > 0 and <= 150) hottest = Math.Max(hottest ?? 0, celsius);
                }
                finally { Release(row); }
            }
            return hottest;
        }
        catch (Exception error) when (error is COMException or RuntimeBinderException or InvalidCastException or UnauthorizedAccessException)
        { return null; }
        finally
        {
            Release(rows);
            Release(service);
            Release(locator);
        }

        static void Release(object? value)
        {
            if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
        }
    }

    public void Dispose()
    {
        _network.Dispose();
        _hardware.Dispose();
    }
}
