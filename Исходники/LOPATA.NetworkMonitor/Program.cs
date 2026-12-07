using System.ServiceProcess;
using Lopata.Network;

namespace Lopata.NetworkMonitor;

internal static class Program
{
    private static void Main() => ServiceBase.Run(new NetworkMonitorService());
}

internal sealed class NetworkMonitorService : ServiceBase
{
    private CancellationTokenSource? _shutdown;
    private Task? _server;

    internal NetworkMonitorService()
    {
        ServiceName = NetworkMonitorProtocol.ServiceName;
        CanStop = true;
    }

    protected override void OnStart(string[] args)
    {
        _shutdown = new CancellationTokenSource();
        var token = _shutdown.Token;
        _server = Task.Run(() => MonitorPipe.RunAsync(Report, token));
    }

    private void Report(string message)
    {
        try { EventLog.WriteEntry(message, System.Diagnostics.EventLogEntryType.Warning); }
        catch (Exception error) when (error is InvalidOperationException or System.ComponentModel.Win32Exception or
            System.Security.SecurityException or UnauthorizedAccessException) { }
    }

    protected override void OnStop()
    {
        _shutdown?.Cancel();
        try { _server?.Wait(TimeSpan.FromSeconds(4)); }
        catch (AggregateException error) when (error.InnerException is OperationCanceledException) { }
        _shutdown?.Dispose();
    }
}
