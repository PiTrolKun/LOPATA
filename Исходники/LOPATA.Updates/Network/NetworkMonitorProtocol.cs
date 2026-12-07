using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.IO.Pipes;
using System.Security.Principal;

namespace Lopata.Network;

public readonly record struct NetworkProcessIdentity(int Pid, long StartedAtUtcTicks, bool IncludeChildren);
public readonly record struct WindowsNetworkSnapshot(long SourceId, NetworkActivitySnapshot Traffic, int EventsLost, bool CoverageComplete);

public static class NetworkMonitorProtocol
{
    public const string ServiceName = "LOPATA.NetworkMonitor";
    public const string PipeName = "LOPATA.NetworkMonitor.1";
    public const int MaximumProcesses = 256;
    public const int ProcessSize = sizeof(int) + sizeof(long) + 1;
    public const int SnapshotSize = 5 * sizeof(long) + sizeof(int) + 1;
    public const PipeAccessRights ClientRights = PipeAccessRights.ReadData | PipeAccessRights.WriteData |
        PipeAccessRights.ReadAttributes | PipeAccessRights.ReadPermissions | PipeAccessRights.Synchronize;

    [SupportedOSPlatform("windows")]
    public static async Task<WindowsNetworkSnapshot?> TryReadAsync(IReadOnlyList<NetworkProcessIdentity> processes,
        CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromMilliseconds(350));
        try
        {
            using var pipe = new NamedPipeClientStream(".", PipeName, ClientRights, PipeOptions.Asynchronous,
                TokenImpersonationLevel.Identification, HandleInheritability.None);
            await pipe.ConnectAsync(deadline.Token).ConfigureAwait(false);
            if (pipe.GetAccessControl().GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner ||
                !owner.IsWellKnown(WellKnownSidType.LocalSystemSid)) return null;
            var request = EncodeProcesses(processes);
            await pipe.WriteAsync(request, deadline.Token).ConfigureAwait(false);
            var reply = new byte[SnapshotSize];
            await pipe.ReadExactlyAsync(reply, deadline.Token).ConfigureAwait(false);
            await pipe.WriteAsync(new byte[] { 1 }, deadline.Token).ConfigureAwait(false);
            return DecodeSnapshot(reply);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException
            or OperationCanceledException && !token.IsCancellationRequested)
        {
            return null;
        }
    }

    public static byte[] EncodeProcesses(IReadOnlyList<NetworkProcessIdentity> processes)
    {
        int count = Math.Min(processes.Count, MaximumProcesses);
        var buffer = new byte[sizeof(int) + count * ProcessSize];
        BinaryPrimitives.WriteInt32LittleEndian(buffer, count);
        for (int i = 0; i < count; i++)
        {
            var process = processes[i];
            var entry = buffer.AsSpan(sizeof(int) + i * ProcessSize, ProcessSize);
            BinaryPrimitives.WriteInt32LittleEndian(entry, process.Pid);
            BinaryPrimitives.WriteInt64LittleEndian(entry[sizeof(int)..], process.StartedAtUtcTicks);
            entry[^1] = process.IncludeChildren ? (byte)1 : (byte)0;
        }
        return buffer;
    }

    public static async Task<NetworkProcessIdentity[]> ReadProcessesAsync(Stream stream, CancellationToken token)
    {
        var countBytes = new byte[sizeof(int)];
        await stream.ReadExactlyAsync(countBytes, token).ConfigureAwait(false);
        int count = BinaryPrimitives.ReadInt32LittleEndian(countBytes);
        if (count < 0 || count > MaximumProcesses) throw new InvalidDataException("Invalid network process count.");
        var buffer = new byte[count * ProcessSize];
        await stream.ReadExactlyAsync(buffer, token).ConfigureAwait(false);
        var processes = new NetworkProcessIdentity[count];
        for (int i = 0; i < count; i++)
        {
            var entry = buffer.AsSpan(i * ProcessSize, ProcessSize);
            processes[i] = new(BinaryPrimitives.ReadInt32LittleEndian(entry),
                BinaryPrimitives.ReadInt64LittleEndian(entry[sizeof(int)..]), entry[^1] == 1);
        }
        return processes;
    }

    public static byte[] EncodeSnapshot(WindowsNetworkSnapshot snapshot)
    {
        var buffer = new byte[SnapshotSize];
        BinaryPrimitives.WriteInt64LittleEndian(buffer, snapshot.SourceId);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(8), snapshot.Traffic.ReceivedBytes);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(16), snapshot.Traffic.SentBytes);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(24), snapshot.Traffic.ReceivedAt);
        BinaryPrimitives.WriteInt64LittleEndian(buffer.AsSpan(32), snapshot.Traffic.SentAt);
        BinaryPrimitives.WriteInt32LittleEndian(buffer.AsSpan(40), snapshot.EventsLost);
        buffer[^1] = snapshot.CoverageComplete ? (byte)1 : (byte)0;
        return buffer;
    }

    public static WindowsNetworkSnapshot? DecodeSnapshot(byte[] buffer)
    {
        if (buffer.Length != SnapshotSize) return null;
        long source = BinaryPrimitives.ReadInt64LittleEndian(buffer);
        long received = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(8));
        long sent = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(16));
        long receivedAt = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(24));
        long sentAt = BinaryPrimitives.ReadInt64LittleEndian(buffer.AsSpan(32));
        int eventsLost = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(40));
        if (source <= 0 || received < 0 || sent < 0 || receivedAt < 0 || sentAt < 0 || eventsLost < 0) return null;
        return new(source, new(received, sent, receivedAt, sentAt), eventsLost, buffer[^1] == 1);
    }
}
