using System.ComponentModel;
using System.Diagnostics;
using System.Net;
using Microsoft.Diagnostics.Tracing.Parsers;
using Microsoft.Diagnostics.Tracing.Session;
using Lopata.Network;

namespace Lopata.NetworkMonitor;

internal sealed class WindowsNetworkTrace : IDisposable
{
    private readonly object _gate = new();
    private readonly NetworkTrafficLedger _ledger;
    private readonly Action<string> _report;
    private TraceEventSession? _session;
    private bool _ready;
    private bool _disposed;

    internal WindowsNetworkTrace(NetworkTrafficLedger ledger, Action<string> report)
    {
        _ledger = ledger;
        _report = report;
        Epoch = Stopwatch.GetTimestamp();
        _ = Task.Run(Run);
    }

    internal long Epoch { get; }

    internal int ReadLosses()
    {
        lock (_gate)
        {
            if (!_ready || _session is null) return -1;
            try { return _session.EventsLost; }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException or UnauthorizedAccessException) { return -1; }
        }
    }

    private void Run()
    {
        try
        {
            using var trace = new TraceEventSession("LOPATA-NetworkMonitor") { StopOnDispose = true, BufferSizeMB = 8 };
            lock (_gate)
            {
                if (_disposed) return;
                _session = trace;
                trace.EnableKernelProvider(KernelTraceEventParser.Keywords.NetworkTCPIP | KernelTraceEventParser.Keywords.Process);
            }
            var source = trace.Source;
            var kernel = source.Kernel;
            kernel.ProcessStart += item => _ledger.StartProcess(item.ProcessID, item.ParentID, item.TimeStamp.ToUniversalTime().Ticks);
            kernel.ProcessStop += item => _ledger.StopProcess(item.ProcessID, item.TimeStamp.ToUniversalTime().Ticks);
            kernel.TcpIpSend += item => Record(item.ProcessID, item.TimeStamp, item.daddr, item.size, false);
            kernel.TcpIpRecv += item => Record(item.ProcessID, item.TimeStamp, item.saddr, item.size, true);
            kernel.TcpIpSendIPV6 += item => Record(item.ProcessID, item.TimeStamp, item.daddr, item.size, false);
            kernel.TcpIpRecvIPV6 += item => Record(item.ProcessID, item.TimeStamp, item.saddr, item.size, true);
            kernel.UdpIpSend += item => Record(item.ProcessID, item.TimeStamp, item.daddr, item.size, false);
            kernel.UdpIpRecv += item => Record(item.ProcessID, item.TimeStamp, item.saddr, item.size, true);
            kernel.UdpIpSendIPV6 += item => Record(item.ProcessID, item.TimeStamp, item.daddr, item.size, false);
            kernel.UdpIpRecvIPV6 += item => Record(item.ProcessID, item.TimeStamp, item.saddr, item.size, true);
            lock (_gate)
            {
                if (_disposed) return;
                _ready = true;
            }
            source.Process();
        }
        catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException
            or UnauthorizedAccessException or NotSupportedException)
        {
            _report($"Network trace stopped ({error.GetType().Name}, 0x{error.HResult:X8}).");
        }
        finally
        {
            lock (_gate) { _ready = false; _session = null; }
        }
    }

    private void Record(int pid, DateTime at, IPAddress address, int bytes, bool received)
    {
        if (pid > 0 && bytes > 0 && NetworkHttp.IsExternalAddress(address))
            _ledger.Record(pid, at.ToUniversalTime().Ticks, bytes, received);
    }

    public void Dispose()
    {
        TraceEventSession? session;
        lock (_gate)
        {
            _disposed = true;
            _ready = false;
            session = _session;
        }
        session?.Dispose();
    }
}
