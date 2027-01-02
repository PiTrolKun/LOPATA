using System.IO;
using System.Text.RegularExpressions;
using AIHub.Models;
using static AIHub.Services.Reports.ReportActivity;
using static AIHub.Services.Reports.ReportFlags;

namespace AIHub.Services.Reports;

internal delegate Task<string> ReportExchange(string body, CancellationToken token);

internal sealed partial class ReportCenter : IDisposable
{
    // Normal recovery restores the same workspace. Safe mode and worker launches remain offline.
    internal static bool IsReportSession(IEnumerable<string> arguments) =>
        arguments.All(a => a is "--background" or "--recover-session");

    internal static ReportCenter? Open(Func<ComputerPassport?>? passport = null, Func<string>? language = null)
    {
#if LOPATA_REPORTS && !UPDATE_STAND && !DEBUG
        return OfficialReports.Open(passport,language);
#else
        return null;
#endif
    }

    private readonly ReportStore _store;
    private readonly ReportEnvironment _env;
    private readonly Func<DateTimeOffset> _now;
    private readonly ReportExchange _exchange;
    private readonly Func<bool> _online;
    private readonly bool _demo;
    private readonly object _schedule = new(), _data = new(), _wire = new();
    private Task _tail = Task.CompletedTask;
    private readonly CancellationTokenSource _shutdown = new();
    private CancellationTokenSource _permission = new();
    private volatile bool _disposed, _storageFault;
    private int _pendingDecisions;
    private bool Blocked => _storageFault || Volatile.Read(ref _pendingDecisions) != 0;
    private volatile ReportChoice _choice;
    private volatile ReportActivity _status, _network;
    private ReportLedger _ledger;
    internal event Action? Changed;
    internal ReportChoice Choice => _choice;
    internal ReportEnvironment Context => _env;
    internal ReportActivity Activity => _network != Idle ? _network : _status;
    internal static bool ValidAlias(string? alias) => string.IsNullOrEmpty(alias) ||
        Regex.IsMatch(alias,@"\A[a-zA-Zа-яА-ЯёЁ0-9][a-zA-Zа-яА-ЯёЁ0-9 ._-]{0,31}\z",RegexOptions.CultureInvariant);

    internal ReportCenter(string directory, ReportEnvironment env, ReportExchange exchange, Func<bool> online,
        Func<DateTimeOffset>? now = null, bool demo = false)
    {
        _store = new(directory);
        _env = env;
        _exchange = exchange;
        _online = online;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _demo = demo;
        try { _ledger = _store.Read(); }
        catch { _ledger = new(); _status = Error; }
        _choice = _ledger.Choice;
    }
    private void Notify()
    {
        if (!_disposed) try { Changed?.Invoke(); } catch { /* Never affect a model or the user's work. */ }
    }
    internal string[] Preview()
    {
        lock (_data)
        {
            if (Blocked || _choice.Flags == None) return [];
            var packets = _ledger.Queue.Select(p => p.Body).ToList();
            if (_ledger.Current is { Flags: not None } batch) packets.Add(batch.Body());
            return packets.ToArray();
        }
    }
    internal ReportHistory[] History() { lock (_data) return _ledger.History.ToArray(); }

    // Only the scheduler handoff runs on a worker's checkpoint thread. No journal I/O or callbacks there.
    private Task<bool> Write(Action<ReportLedger> change, bool collecting = false, bool decision = false)
    {
        lock (_schedule)
        {
            if (_disposed || (Blocked && !decision)) return Task.FromResult(false);
            var task = _tail.ContinueWith(_ =>
            {
                if (collecting) { _status = Collecting; Notify(); }
                bool done = false, wake = false;
                lock (_data)
                {
                    try
                    {
                        var last = _ledger.Queue.LastOrDefault()?.Id;
                        int jobsBefore = _ledger.Jobs.Count;
                        change(_ledger);
                        // Finish already accepted writes even during shutdown. A narrower
                        // decision can also make a previously unfinished draft ready.
                        if ((collecting || decision) && Volatile.Read(ref _deliveryStarted) != 0)
                            _ledger.SealReady(_now(),jobsBefore > _ledger.Jobs.Count);
                        if (_ledger.Choice.Decided) _store.Write(_ledger);
                        _choice = _ledger.Choice;
                        if (decision) _storageFault = false;
                        if (collecting || decision) _status = _ledger.Queue.Count != 0 ? Waiting : Idle;
                        wake = _ledger.Queue.Count != 0 && (decision || collecting && last != _ledger.Queue[^1].Id);
                        done = true;
                    }
                    catch
                    {
                        _status = Error;
                        _storageFault = true;
                        // Never restore a previous opt-in after a failed attempt to withdraw it.
                        if (decision) _store.InvalidateDecision();
                        try { _ledger = _store.Read(); } catch { _ledger = new(); }
                        _choice = _ledger.Choice;
                    }
                }
                if (decision) Interlocked.Decrement(ref _pendingDecisions);
                if (done && wake) WakeSender();
                Notify();
                return done;
            }, CancellationToken.None, TaskContinuationOptions.None,TaskScheduler.Default);
            _tail = task;
            return task;
        }
    }

    internal Task<bool> SaveAsync(ReportFlags flags, string? alias)
    {
        alias = flags == None ? "" : alias?.Trim() ?? "";
        if ((flags & ~All) != 0 || !ValidAlias(alias)) return Task.FromResult(false);
        lock (_wire)
        {
            if (_disposed) return Task.FromResult(false);
            // Reapplying a persisted decision must not cancel an in-flight packet
            // or block events. A first refusal is always a real decision.
            if (!Blocked && Choice is { Decided:true } current && current.Flags == flags && current.Alias == alias)
            {
                WakeSender();
                return Task.FromResult(true);
            }
            return ChangeLocked(l => l.Change(flags,alias));
        }
    }
    internal Task<bool> ResetCodeAsync()
    {
        lock (_wire) return ChangeLocked(l =>
        {
            if (l.Choice.Flags.HasFlag(General)) l.Change(l.Choice.Flags,l.Choice.Alias,true);
        });
    }
    private Task<bool> ChangeLocked(Action<ReportLedger> change)
    {
        if (_disposed) return Task.FromResult(false);
        Interlocked.Increment(ref _pendingDecisions);
        _ = _permission.CancelAsync();
        _permission = new();
        _network = Idle;
        return Write(change,decision:true);
    }
    internal Task<bool> ClearHistoryAsync() => Write(l => l.History.Clear());
    internal Task DrainAsync() { lock (_schedule) return _tail; }
    internal bool Accepts(ReportFlags mask) => !_disposed && !Blocked && (Choice.Flags & mask) != None;
    internal void Post(Action<ReportLedger> change)
    {
        if (Accepts(All)) _ = Write(change,true);
    }
    internal void Observe(ReportTransition e)
    {
        var time = _now();
        Post(l => l.Apply(e,time,_env));
    }
    internal void Issue(string key,string tool,string issue,string recovery)
    {
        var time = _now();
        Post(l => l.StopIssue(key,tool,issue,recovery,time,_env));
    }

    internal static ReportEnvironment ExampleEnvironment => new("0.11.80-beta","Windows 11","ru",
        () => new("Intel Core i7","NVIDIA GeForce RTX 4070",32,12));
    internal static ReportCenter CreateDemo(string emptyTempDirectory)
    {
        if (Directory.Exists(emptyTempDirectory) && Directory.EnumerateFileSystemEntries(emptyTempDirectory).Any())
            throw new InvalidOperationException("Reports.DemoDirectory");
        return new(emptyTempDirectory,ExampleEnvironment,async (body,token) =>
        {
            await Task.Delay(1200,token);
            using var doc = System.Text.Json.JsonDocument.Parse(body);
            return System.Text.Json.JsonSerializer.Serialize(new { ok=true, id=doc.RootElement.GetProperty("packetId").GetString(),ready=true });
        }, () => true, demo:true);
    }

    internal async Task RunDemoAsync()
    {
        if (!_demo || !Accepts(All)) return;
        var choice = Choice;
        _status = Collecting;
        Notify();
        await Task.Delay(1000).ConfigureAwait(false);
        if (_disposed || Blocked || choice != Choice) return;
        if (!await Write(l => ReportSamples.Example(l,_now(),_env)).ConfigureAwait(false)) return;
        _network = Sending;
        Notify();
        await Task.Delay(1400).ConfigureAwait(false);
        if (_disposed || Blocked || choice != Choice) return;
        _network = Idle;
        _status = Delivered;
        await Write(l => l.Record(_now(),choice.Flags,Delivered)).ConfigureAwait(false);
    }
    public void Dispose()
    {
        lock (_wire)
        {
            if (_disposed) return;
            _disposed = true;
            ReportEvents.Detach(this);
            _ = _shutdown.CancelAsync();
            _ = _permission.CancelAsync();
        }
        // The journal tail contains only local writes. Never join the sender or
        // wait on a network acknowledgement while closing the application.
        var pending = DrainAsync();
        if (!pending.IsCompleted && Task.CurrentId != pending.Id)
        {
            try { pending.Wait(TimeSpan.FromMilliseconds(350)); }
            catch (AggregateException) { /* Closing must not depend on optional reports. */ }
        }
    }
}
