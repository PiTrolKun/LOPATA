using System.Diagnostics;
using System.Net;
using Lopata.Network;

namespace AIHub.Services;

internal sealed class HeaderNetworkUsage : IDisposable
{
    private static HeaderNetworkUsage? _current;
    private readonly CancellationTokenSource _stop = new();
    private readonly NetworkPeerActivity _peers = new();
    private NetworkMeterReading _reading = NetworkMeterReading.Empty;
    private readonly Task _sampler;

    private HeaderNetworkUsage()
    {
        _sampler = Task.Run(() => SampleAsync(_stop.Token));
    }

    internal static void Start() => _current ??= new HeaderNetworkUsage();
    internal static void Stop() => Interlocked.Exchange(ref _current, null)?.Dispose();

    internal static NetworkMeterReading Read() => _current?.ReadCurrent() ?? NetworkMeterReading.Empty;

    private NetworkMeterReading ReadCurrent()
    {
        var reading = Volatile.Read(ref _reading);
        return Stopwatch.GetElapsedTime(reading.SampledAt) > TimeSpan.FromSeconds(2)
            ? NetworkMeterReading.Empty with { ReceiveAt = reading.ReceiveAt, SendAt = reading.SendAt }
            : reading;
    }

    internal static bool IsExternalAddress(IPAddress address) => NetworkHttp.IsExternalAddress(address);

    private async Task SampleAsync(CancellationToken token)
    {
        var previousLocal = default(NetworkActivitySnapshot);
        WindowsNetworkSnapshot? previousSystem = null;
        long previousTime = Stopwatch.GetTimestamp();
        long lastReceive = 0, lastSend = 0;

        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
            do
            {
                var ids = _peers.FindProcesses();
                var roots = OwnedProcessRegistry.Shared.GetSnapshot().Select(item => item.Pid).ToHashSet();
                var identities = ids.Select(pair => new NetworkProcessIdentity(pair.Key, pair.Value.Ticks, roots.Contains(pair.Key))).ToArray();
                var system = await NetworkMonitorProtocol.TryReadAsync(identities, token).ConfigureAwait(false);
                var now = Stopwatch.GetTimestamp();
                var seconds = Stopwatch.GetElapsedTime(previousTime, now).TotalSeconds;
                var local = ProcessNetworkActivity.Read();
                var peer = _peers.ReadActivity(ids, previousTime, now);
                var received = local.ReceivedBytes - previousLocal.ReceivedBytes + peer.ReceivedBytes;
                var sent = local.SentBytes - previousLocal.SentBytes + peer.SentBytes;
                bool systemMeasured = false;
                if (system is { } current && previousSystem is { } prior && current.SourceId == prior.SourceId &&
                    current.Traffic.ReceivedBytes >= prior.Traffic.ReceivedBytes && current.Traffic.SentBytes >= prior.Traffic.SentBytes)
                {
                    var transportReceived = current.Traffic.ReceivedBytes - prior.Traffic.ReceivedBytes;
                    var transportSent = current.Traffic.SentBytes - prior.Traffic.SentBytes;
                    systemMeasured = current.CoverageComplete && prior.CoverageComplete && current.EventsLost == prior.EventsLost;
                    received = systemMeasured ? transportReceived : Math.Max(received, transportReceived);
                    sent = systemMeasured ? transportSent : Math.Max(sent, transportSent);
                }
                var measured = system?.Traffic ?? default;
                lastReceive = Math.Max(lastReceive, Math.Max(Math.Min(now, measured.ReceivedAt), Math.Max(local.ReceivedAt, peer.ReceivedAt)));
                lastSend = Math.Max(lastSend, Math.Max(Math.Min(now, measured.SentAt), Math.Max(local.SentAt, peer.SentAt)));
                Volatile.Write(ref _reading, new NetworkMeterReading(now,
                    NetworkMeterReading.Rate(received, seconds, systemMeasured),
                    NetworkMeterReading.Rate(sent, seconds, systemMeasured), systemMeasured, lastReceive, lastSend));

                previousTime = now;
                previousLocal = local;
                previousSystem = system;
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _ = _sampler.ContinueWith(_ => _stop.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
