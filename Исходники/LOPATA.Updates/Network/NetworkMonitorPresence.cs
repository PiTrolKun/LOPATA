using System.Runtime.Versioning;

namespace Lopata.Network;

[SupportedOSPlatform("windows")]
public sealed class NetworkMonitorPresence : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _loop;

    public NetworkMonitorPresence()
    {
        _loop = Task.Run(() => RegisterAsync(_stop.Token));
    }

    private static async Task RegisterAsync(CancellationToken token)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            do
            {
                await NetworkMonitorProtocol.TryReadAsync([], token).ConfigureAwait(false);
            } while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _ = _loop.ContinueWith(_ => _stop.Dispose(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
