using static AIHub.Services.Reports.ReportActivity;

namespace AIHub.Services.Reports;

internal sealed partial class ReportCenter
{
    private readonly SemaphoreSlim _single = new(1,1);
    private readonly SemaphoreSlim _wake = new(0,1);
    private int _deliveryStarted;
    private bool DeliveryEnabled => Volatile.Read(ref _deliveryStarted) != 0 && !_disposed;
    private void WakeSender()
    {
        if (!DeliveryEnabled || _wake.CurrentCount != 0) return;
        try { _wake.Release(); }
        catch (SemaphoreFullException) { /* Another commit already woke the same sender. */ }
    }
    internal void RunDeliveryLoop()
    {
        if (_demo || _disposed || Interlocked.Exchange(ref _deliveryStarted,1) != 0) return;
        // Enqueue recovery ahead of new events. Older builds kept completed
        // work in Current until midnight. Preserve its packet ID and bytes.
        if (Accepts(ReportFlags.All))
            _ = Write(l => l.SealReady(_now()));
        WakeSender();
        _ = Task.Run(DeliveryLoopAsync);
    }
    private async Task DeliveryLoopAsync()
    {
        var token = _shutdown.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                // New packets wake immediately. The timer only polls for
                // restored connectivity, expiry and the next retry deadline.
                await _wake.WaitAsync(TimeSpan.FromSeconds(Random.Shared.Next(20,61)),token).ConfigureAwait(false);
                if (!Accepts(ReportFlags.All)) continue;
                await DrainAsync().ConfigureAwait(false);
                lock (_data) if (_ledger.Queue.Count == 0) continue;
                await SendAsync(false,background:true).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            catch { _status = Error; Notify(); }
        }
    }

    internal Task<ReportActivity> PingAsync() => SendAsync(true);
    internal Task<ReportActivity> DeliverAsync() => SendAsync(false);
    private async Task<ReportActivity> SendAsync(bool ping,bool background=false)
    {
        if (_disposed || Blocked || !ping && !Accepts(ReportFlags.All)) return Disabled;
        if (background) await _single.WaitAsync(_shutdown.Token).ConfigureAwait(false);
        else if (!await _single.WaitAsync(0).ConfigureAwait(false)) return Waiting;
        CancellationToken epoch = default;
        try
        {
            lock (_wire) epoch = _permission.Token;
            var now = _now();
            ReportPacket? packet = null;
            if (!ping)
            {
                await DrainAsync().ConfigureAwait(false);
                bool rotate;
                lock (_data)
                    rotate = _ledger.Current is { } current &&
                        (current.Day != DateOnly.FromDateTime(now.UtcDateTime) || current.Version != _env.Version)
                        || _ledger.Queue.Any(p => p.Created.AddDays(14) <= now);
                if (rotate && !await Write(l => l.Rotate(now,_env.Version)).ConfigureAwait(false)) return Error;
                lock (_data)
                {
                    packet = _ledger.Queue.FirstOrDefault(p => p.Next <= now);
                    if (packet == null) return _status = _ledger.Queue.Count == 0 ? Idle : Waiting;
                    if (!ReportStore.Allowed(packet,_ledger.Choice)) return _status = Invalid;
                }
            }
            if (!_online()) return _status = Offline;
            string id = packet?.Id ?? Guid.NewGuid().ToString("N");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token,epoch);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            ReportActivity result;
            try
            {
                Task<string> request;
                lock (_wire)
                {
                    if (_disposed || Blocked || epoch.IsCancellationRequested ||
                        packet != null && !ReportStore.Allowed(packet,Choice)) return Disabled;
                    _network = ping ? Checking : Sending;
                    request = _exchange(packet?.Body ?? ReportProtocol.Ping(id), timeout.Token);
                }
                Notify();
                var raw = await request.WaitAsync(timeout.Token).ConfigureAwait(false);
                result = ReportProtocol.Reply(raw,id,ping);
            }
            catch (OperationCanceledException) { result = ReportActivity.Timeout; }
            catch { result = Unavailable; }
            finally { _network = Idle; }
            if (epoch.IsCancellationRequested || _disposed || Blocked) return Disabled;
            _status = result;
            if (packet != null)
            {
                if (!await Write(l =>
                {
                    int i = l.Queue.FindIndex(p => p.Id == id);
                    if (i < 0 || epoch.IsCancellationRequested) return;
                    l.Record(_now(),packet.Flags,result);
                    if (result is Delivered or Invalid or Conflict) l.Queue.RemoveAt(i);
                    else
                    {
                        var wait = packet.Attempts switch
                        {
                            0 => TimeSpan.FromMinutes(15), 1 => TimeSpan.FromHours(2), _ => TimeSpan.FromDays(1)
                        };
                        l.Queue[i] = packet with { Attempts=packet.Attempts+1, Next=_now()+wait };
                    }
                }).ConfigureAwait(false)) return Error;
                // Drain other ready records even if this one is backing off.
                lock (_data) if (_ledger.Queue.Any(p => p.Next <= _now())) WakeSender();
            }
            return result;
        }
        finally { _single.Release(); Notify(); }
    }
}
