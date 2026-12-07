using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Security;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;

namespace AIHub.Services;

internal sealed class HeaderNetworkUsage : IDisposable
{
    private readonly object _gate = new();
    private TraceEventSession? _session;
    private bool _disposed;
    private volatile bool _active;
    private long _received;
    private long _sent;
    private static long _modelBytesReceived;
    private Dictionary<int, DateTime> _processes = [];

    internal HeaderNetworkUsage()
    {
        AppDomain.CurrentDomain.ProcessExit += StopOnExit;
        _ = Task.Run(ReadNetworkEvents);
    }

    private void StopOnExit(object? sender, EventArgs e) => Dispose();

    internal static bool IsExternalAddress(IPAddress address) =>
        !IPAddress.IsLoopback(address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address)
        && !address.Equals(IPAddress.Any) && !address.Equals(IPAddress.IPv6Any);

    internal static void RecordDownload(Uri? address, int bytes)
    {
        if (address is { IsLoopback: false } && bytes > 0) Interlocked.Add(ref _modelBytesReceived, bytes);
    }

    internal (long Received, long Sent, long ModelBytes, bool Complete) Counters() =>
        (Interlocked.Read(ref _received), Interlocked.Read(ref _sent), Interlocked.Read(ref _modelBytesReceived), _active);

    internal void UpdateProcesses(Dictionary<int, DateTime> processes) => Volatile.Write(ref _processes, processes);

    private void ReadNetworkEvents()
    {
        try
        {
            using var trace = new TraceEventSession($"LOPATA-Traffic-{Environment.ProcessId}-{Guid.NewGuid():N}")
            {
                StopOnDispose = true,
                BufferSizeMB = 8
            };
            lock (_gate)
            {
                if (_disposed) return;
                _session = trace;
                trace.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP);
            }
            var source = trace.Source;
            var kernel = source.Kernel;
            kernel.TcpIpSend += item => Record(item.ProcessID, item.TimeStamp, item.daddr, item.size, false);
            kernel.TcpIpRecv += item => Record(item.ProcessID, item.TimeStamp, item.saddr, item.size, true);
            kernel.TcpIpSendIPV6 += item => Record(item.ProcessID, item.TimeStamp, item.daddr, item.size, false);
            kernel.TcpIpRecvIPV6 += item => Record(item.ProcessID, item.TimeStamp, item.saddr, item.size, true);
            kernel.UdpIpSend += item => Record(item.ProcessID, item.TimeStamp, item.daddr, item.size, false);
            kernel.UdpIpRecv += item => Record(item.ProcessID, item.TimeStamp, item.saddr, item.size, true);
            kernel.UdpIpSendIPV6 += item => Record(item.ProcessID, item.TimeStamp, item.daddr, item.size, false);
            kernel.UdpIpRecvIPV6 += item => Record(item.ProcessID, item.TimeStamp, item.saddr, item.size, true);
            _active = true;
            source.Process();
        }
        catch (Exception error) when (error is UnauthorizedAccessException or Win32Exception or InvalidOperationException
            or IOException or SecurityException or NotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            Debug.WriteLine($"Resource monitor network source: {error.GetType().Name}");
        }
        finally
        {
            _active = false;
            lock (_gate) _session = null;
        }
    }

    private void Record(int pid, DateTime timestamp, IPAddress address, int bytes, bool received)
    {
        if (bytes <= 0 || !Volatile.Read(ref _processes).TryGetValue(pid, out var started)
            || timestamp.ToUniversalTime() < started || !IsExternalAddress(address)) return;
        if (received) Interlocked.Add(ref _received, bytes);
        else Interlocked.Add(ref _sent, bytes);
    }

    public void Dispose()
    {
        AppDomain.CurrentDomain.ProcessExit -= StopOnExit;
        TraceEventSession? session;
        lock (_gate)
        {
            _disposed = true;
            session = _session;
        }
        session?.Dispose();
    }
}
