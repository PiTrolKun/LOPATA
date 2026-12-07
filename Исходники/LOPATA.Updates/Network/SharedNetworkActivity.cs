using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Runtime.Versioning;
using System.Security;

namespace Lopata.Network;

// Telemetry is limited to the Windows logon session and the lifetime of the publisher.
[SupportedOSPlatform("windows")]
public sealed class SharedNetworkActivity : IDisposable
{
    private const int Size = 5 * sizeof(long);
    private readonly MemoryMappedFile _mapping;
    private readonly MemoryMappedViewAccessor _view;
    private readonly Timer _timer;
    private readonly object _gate = new();
    private long _sequence;
    private bool _disposed;

    private SharedNetworkActivity(MemoryMappedFile mapping)
    {
        _mapping = mapping;
        _view = mapping.CreateViewAccessor(0, Size, MemoryMappedFileAccess.ReadWrite);
        Publish();
        _timer = new Timer(_ => Publish(), null, 200, 200);
    }

    public static SharedNetworkActivity? StartPublishing()
    {
        try
        {
            using var self = Process.GetCurrentProcess();
            var mapping = MemoryMappedFile.CreateNew(Name(self.Id, self.StartTime.ToUniversalTime().Ticks), Size);
            try { return new SharedNetworkActivity(mapping); }
            catch { mapping.Dispose(); throw; }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            return null;
        }
    }

    public static NetworkActivitySnapshot? Read(int pid, DateTime start)
    {
        try
        {
            using var mapping = MemoryMappedFile.OpenExisting(Name(pid, start.ToUniversalTime().Ticks), MemoryMappedFileRights.Read);
            using var view = mapping.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
            long before = view.ReadInt64(0);
            if (before == 0 || (before & 1) != 0) return null;
            Thread.MemoryBarrier();
            NetworkActivitySnapshot sample = new(view.ReadInt64(8), view.ReadInt64(16), view.ReadInt64(24), view.ReadInt64(32));
            Thread.MemoryBarrier();
            return before == view.ReadInt64(0) && sample.ReceivedBytes >= 0 && sample.SentBytes >= 0 ? sample : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return null;
        }
    }

    private static string Name(int pid, long startedAt) => $"Local\\LOPATA.NetworkActivity.1.{pid}.{startedAt}";

    private void Publish()
    {
        lock (_gate)
        {
            if (_disposed) return;
            var sample = ProcessNetworkActivity.Read();
            _view.Write(0, ++_sequence);
            Thread.MemoryBarrier();
            _view.Write(8, sample.ReceivedBytes);
            _view.Write(16, sample.SentBytes);
            _view.Write(24, sample.ReceivedAt);
            _view.Write(32, sample.SentAt);
            Thread.MemoryBarrier();
            _view.Write(0, ++_sequence);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            _view.Dispose();
            _mapping.Dispose();
        }
    }
}
