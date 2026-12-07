using System.Diagnostics;
using Lopata.Network;

namespace Lopata.NetworkMonitor;

internal readonly record struct NetworkOwner(string User, int Session, string InstallRoot);

internal sealed class NetworkTrafficLedger
{
    private const int PendingLimit = 8192;
    private static readonly TimeSpan Retention = TimeSpan.FromSeconds(4);
    private readonly object _gate = new();
    private readonly Dictionary<int, ProcessEvent> _processes = [];
    private readonly Dictionary<NetworkOwner, OwnerTraffic> _owners = [];
    private readonly Queue<Transfer> _pending = [];
    private long _lastCleanup;

    private sealed record ProcessEvent(int Parent, long Started, long Stopped = 0);
    private readonly record struct RegisteredProcess(NetworkProcessIdentity Identity, long Renewed, long TraceStart, long RegisteredUtc);
    private readonly record struct Transfer(int Pid, long Timestamp, long ReadAt, int Bytes, bool Received);
    private sealed class OwnerTraffic
    {
        internal readonly Dictionary<int, RegisteredProcess> Roots = [];
        internal NetworkActivitySnapshot Totals;
        internal long LastRequest;
    }

    internal bool IsDescendant(int pid, int parent, long parentStart)
    {
        lock (_gate) return IsChildOf(pid, parent, parentStart, _processes.GetValueOrDefault(parent)?.Started ?? 0, DateTime.UtcNow.Ticks);
    }

    internal void StartProcess(int pid, int parent, long at)
    {
        if (pid <= 0 || pid == parent) return;
        lock (_gate) _processes[pid] = new(parent, at);
    }

    internal void StopProcess(int pid, long timestamp)
    {
        lock (_gate)
        {
            if (_processes.TryGetValue(pid, out var item) && timestamp >= item.Started)
                _processes[pid] = item with { Stopped = timestamp };
        }
    }

    internal NetworkActivitySnapshot Register(NetworkOwner owner, IEnumerable<NetworkProcessIdentity> processes)
    {
        lock (_gate)
        {
            long now = Stopwatch.GetTimestamp();
            Cleanup(now);
            if (!_owners.TryGetValue(owner, out var entry)) _owners.Add(owner, entry = new());
            entry.LastRequest = now;
            long nowUtc = DateTime.UtcNow.Ticks;
            foreach (var process in processes)
            {
                long traced = _processes.TryGetValue(process.Pid, out var item) && item.Stopped == 0
                    && item.Started >= process.StartedAtUtcTicks ? item.Started : 0;
                entry.Roots[process.Pid] = new(process, now, traced, nowUtc);
            }

            for (int count = _pending.Count; count > 0; count--)
            {
                var transfer = _pending.Dequeue();
                if (!TryCredit(transfer)) _pending.Enqueue(transfer);
            }
            return entry.Totals;
        }
    }

    internal void Record(int pid, long timestamp, int bytes, bool received)
    {
        lock (_gate)
        {
            var transfer = new Transfer(pid, timestamp, Stopwatch.GetTimestamp(), bytes, received);
            if (_owners.Count > 0 && !TryCredit(transfer))
            {
                if (_pending.Count == PendingLimit) _pending.Dequeue();
                _pending.Enqueue(transfer);
            }
        }
    }

    private bool TryCredit(Transfer transfer)
    {
        foreach (var entry in _owners.Values)
        {
            if (!BelongsTo(entry, transfer)) continue;
            var previous = entry.Totals;
            entry.Totals = transfer.Received
                ? previous with { ReceivedBytes = previous.ReceivedBytes + transfer.Bytes, ReceivedAt = Math.Max(previous.ReceivedAt, transfer.ReadAt) }
                : previous with { SentBytes = previous.SentBytes + transfer.Bytes, SentAt = Math.Max(previous.SentAt, transfer.ReadAt) };
            return true;
        }
        return false;
    }

    private bool BelongsTo(OwnerTraffic entry, Transfer transfer)
    {
        int pid = transfer.Pid;
        if (entry.Roots.TryGetValue(pid, out var registered))
        {
            return transfer.Timestamp >= registered.Identity.StartedAtUtcTicks &&
                (!_processes.TryGetValue(pid, out var trace) || MatchesRegistration(trace, registered.TraceStart, registered.RegisteredUtc) &&
                    (trace.Stopped == 0 || transfer.Timestamp <= trace.Stopped));
        }
        if (!_processes.TryGetValue(pid, out var item) || transfer.Timestamp < item.Started ||
            (item.Stopped != 0 && transfer.Timestamp > item.Stopped)) return false;
        return entry.Roots.Values.Any(root => root.Identity.IncludeChildren &&
            IsChildOf(pid, root.Identity.Pid, root.Identity.StartedAtUtcTicks, root.TraceStart, root.RegisteredUtc));
    }

    private static bool MatchesRegistration(ProcessEvent trace, long traceStart, long registeredUtc) =>
        traceStart != 0 ? trace.Started == traceStart : trace.Started <= registeredUtc && trace.Stopped == 0;

    private bool IsChildOf(int pid, int ancestor, long ancestorStart, long traceStart, long registeredUtc)
    {
        for (int depth = 0; depth < 24 && _processes.TryGetValue(pid, out var child); depth++)
        {
            if (child.Parent == ancestor)
                return child.Started >= ancestorStart &&
                    (!_processes.TryGetValue(ancestor, out var parent) || MatchesRegistration(parent, traceStart, registeredUtc)) &&
                    (parent is null || parent.Stopped == 0 || child.Started <= parent.Stopped);
            if (!_processes.TryGetValue(child.Parent, out var next) || next.Started > child.Started ||
                (next.Stopped != 0 && next.Stopped < child.Started)) break;
            pid = child.Parent;
        }
        return false;
    }

    private void Cleanup(long now)
    {
        if (Stopwatch.GetElapsedTime(_lastCleanup, now) < TimeSpan.FromSeconds(1)) return;
        _lastCleanup = now;
        long minimum = DateTime.UtcNow.Subtract(Retention).Ticks;
        foreach (var pair in _processes.Where(pair => pair.Value.Stopped is > 0 && pair.Value.Stopped < minimum).ToArray())
            _processes.Remove(pair.Key);
        foreach (var pair in _owners.ToArray())
        {
            if (Stopwatch.GetElapsedTime(pair.Value.LastRequest, now) > Retention)
                _owners.Remove(pair.Key);
            else
                foreach (var root in pair.Value.Roots.Where(item => Stopwatch.GetElapsedTime(item.Value.Renewed, now) > Retention).ToArray())
                    pair.Value.Roots.Remove(root.Key);
        }
        while (_pending.TryPeek(out var oldest) && Stopwatch.GetElapsedTime(oldest.ReadAt, now) > Retention) _pending.Dequeue();
    }
}
