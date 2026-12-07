using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using LibreHardwareMonitor.Hardware;
using Lopata.Inspector;

namespace Lopata.CpuSensor;

internal static class Program
{
    private static void Main() => ServiceBase.Run(new CpuTemperatureService());
}

internal sealed class CpuTemperatureService : ServiceBase
{
    private CancellationTokenSource? _shutdown;
    private Task? _server;

    internal CpuTemperatureService()
    {
        ServiceName = CpuTemperatureProtocol.ServiceName;
        CanStop = true;
    }

    protected override void OnStart(string[] args)
    {
        _shutdown = new CancellationTokenSource();
        var token = _shutdown.Token;
        _server = Task.Run(() => ServeAsync(token), token);
    }

    protected override void OnStop()
    {
        _shutdown?.Cancel();
        try { _server?.Wait(TimeSpan.FromSeconds(4)); }
        catch (AggregateException error) when (error.InnerException is OperationCanceledException) { }
        _shutdown?.Dispose();
    }

    private static async Task ServeAsync(CancellationToken token)
    {
        var security = ReadOnlyLocalPipe();
        var computer = new Computer { IsCpuEnabled = true };
        try
        {
            computer.Open();
            while (!token.IsCancellationRequested)
            {
                using var pipe = NamedPipeServerStreamAcl.Create(CpuTemperatureProtocol.PipeName, PipeDirection.Out, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 0,
                    CpuTemperatureProtocol.PacketSize, security);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                try
                {
                    var temperature = ReadPackage(computer);
                    await pipe.WriteAsync(CpuTemperatureProtocol.Encode(DateTimeOffset.UtcNow, temperature), token)
                        .ConfigureAwait(false);
                }
                catch (IOException) { }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { computer.Close(); }
    }

    private static PipeSecurity ReadOnlyLocalPipe()
    {
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var security = new PipeSecurity();
        security.SetOwner(system);
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new(system, PipeAccessRights.FullControl, AccessControlType.Allow));
        security.AddAccessRule(new(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null),
            PipeAccessRights.Read | PipeAccessRights.Synchronize, AccessControlType.Allow));
        return security;
    }

    private static double? ReadPackage(Computer computer)
    {
        double? hottest = null;
        foreach (var hardware in computer.Hardware)
        {
            if (hardware.HardwareType != HardwareType.Cpu) continue;
            hardware.Update();
            var reading = hardware.Sensors.Where(s => s.SensorType == SensorType.Temperature && s.Value is > 0 and <= 150)
                .Where(s => s.Name is "CPU Package" or "Core (Tctl/Tdie)" or "Core (Tdie)" or "Core (Tctl)")
                .Select(s => (double?)s.Value).Max();
            if (reading is { } degrees) hottest = Math.Max(hottest ?? 0, degrees);
        }
        return hottest;
    }
}
