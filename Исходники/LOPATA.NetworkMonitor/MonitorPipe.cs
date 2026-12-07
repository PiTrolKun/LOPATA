using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security;
using System.Security.AccessControl;
using System.Security.Principal;
using Lopata.Network;

namespace Lopata.NetworkMonitor;

internal static class MonitorPipe
{
    internal static async Task RunAsync(Action<string> report, CancellationToken token)
    {
        var security = PipeSecurity();
        WindowsNetworkTrace? trace = null;
        NetworkTrafficLedger? ledger = null;
        long lastClient = 0;
        long lastWarning = 0;
        const int timeout = 1000;
        try
        {
            using var pipe = NamedPipeServerStreamAcl.Create(NetworkMonitorProtocol.PipeName, PipeDirection.InOut, 1,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 4096, security);
            while (!token.IsCancellationRequested)
            {
                if (trace is not null && Stopwatch.GetElapsedTime(lastClient) > TimeSpan.FromSeconds(12))
                {
                    trace.Dispose();
                    trace = null;
                    ledger = null;
                }
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(timeout);
                try
                {
                    await pipe.WaitForConnectionAsync(deadline.Token).ConfigureAwait(false);
                    var processes = await NetworkMonitorProtocol.ReadProcessesAsync(pipe, deadline.Token).ConfigureAwait(false);
                    var peer = MonitorPeer.Read(pipe);
                    if (trace is null || trace.ReadLosses() < 0 && Stopwatch.GetElapsedTime(trace.Epoch) > TimeSpan.FromSeconds(4))
                    {
                        trace?.Dispose();
                        ledger = new NetworkTrafficLedger();
                        trace = new WindowsNetworkTrace(ledger, report);
                    }
                    lastClient = Stopwatch.GetTimestamp();
                    var admitted = new List<NetworkProcessIdentity> { peer.Identity };
                    bool coverage = processes.Length < NetworkMonitorProtocol.MaximumProcesses;
                    foreach (var process in processes)
                        if (peer.TryAdmit(ledger!, process)) admitted.Add(process);
                        else coverage = false;
                    var snapshot = ledger!.Register(peer.Owner, admitted);
                    int losses = trace.ReadLosses();
                    var packet = NetworkMonitorProtocol.EncodeSnapshot(new(losses < 0 ? 0 : trace.Epoch, snapshot, losses, coverage));
                    await pipe.WriteAsync(packet, deadline.Token).ConfigureAwait(false);
                    var acknowledgment = new byte[1];
                    await pipe.ReadExactlyAsync(acknowledgment, deadline.Token).ConfigureAwait(false);
                }
                catch (Exception error) when (error is IOException or OperationCanceledException or SecurityException or
                    UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException)
                {
                    if (token.IsCancellationRequested) break;
                    if (error is not IOException and not OperationCanceledException &&
                        Stopwatch.GetElapsedTime(lastWarning) > TimeSpan.FromSeconds(30))
                    {
                        lastWarning = Stopwatch.GetTimestamp();
                        report(error is UnauthorizedAccessException
                            ? $"Monitor peer rejected. {error.Message}"
                            : $"Monitor channel unavailable ({error.GetType().Name}, 0x{error.HResult:X8}).");
                    }
                }
                finally
                {
                    if (pipe.IsConnected) pipe.Disconnect();
                }
            }
        }
        finally { trace?.Dispose(); }
    }

    private static PipeSecurity PipeSecurity()
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var security = new PipeSecurity();
        security.SetOwner(system);
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            NetworkMonitorProtocol.ClientRights, AccessControlType.Allow));
        return security;
    }
}
