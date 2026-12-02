using AIHub.Controls.GameSounds;
using AIHub.Services;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameEffectPreview
{
    private readonly GameSoundPlayer _player = new();
    private CancellationTokenSource? _pending;

    internal async Task PlayAsync(Func<CancellationToken, Task<byte[]>> load)
    {
        Stop();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(ApplicationBackgroundOperations.ExitToken);
        _pending = cancellation;
        try
        {
            var pcm = await load(cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            _player.PlayPcm(pcm);
        }
        finally
        {
            if (ReferenceEquals(_pending, cancellation)) _pending = null;
        }
    }

    internal void Stop()
    {
        _pending?.Cancel();
        _player.Invalidate();
    }
}
