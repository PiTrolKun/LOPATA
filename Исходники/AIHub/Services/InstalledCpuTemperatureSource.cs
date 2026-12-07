using System.IO;
using System.IO.Pipes;
using System.Security;
using System.Security.Principal;
using Lopata.Inspector;
using Microsoft.Win32;

namespace AIHub.Services;

internal static class InstalledCpuTemperatureSource
{
    internal static async Task<double?> ReadAsync()
    {
        try
        {
            using var registration = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Services\" + CpuTemperatureProtocol.ServiceName);
            if (registration is null) return null;

            using var pipe = new NamedPipeClientStream(".", CpuTemperatureProtocol.PipeName, PipeDirection.In,
                PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(850));
            await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false);
            if (pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
                !owner.IsWellKnown(WellKnownSidType.LocalSystemSid)) return null;

            var packet = new byte[CpuTemperatureProtocol.PacketSize];
            await pipe.ReadExactlyAsync(packet, timeout.Token).ConfigureAwait(false);
            return CpuTemperatureProtocol.Read(packet, DateTimeOffset.UtcNow);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or UnauthorizedAccessException
            or SecurityException or InvalidOperationException)
        {
            return null;
        }
    }
}
