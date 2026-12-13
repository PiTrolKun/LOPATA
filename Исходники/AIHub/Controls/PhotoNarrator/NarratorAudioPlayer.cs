using System.Windows.Media;

namespace AIHub.Controls.PhotoNarrator;

internal sealed class NarratorAudioPlayer : IDisposable
{
    private readonly MediaPlayer _player = new();
    private readonly Action<string> _error;
    private double _startSeconds;

    internal NarratorAudioPlayer(Action<string> error)
    {
        _error = error;
        _player.MediaFailed += (_, args) =>
        {
            Stop();
            _error(args.ErrorException.Message);
        };
        _player.MediaEnded += (_, _) => Stop();
        _player.MediaOpened += (_, _) =>
        {
            if (IsPlayingOriginal) Seek(_startSeconds);
        };
    }

    internal bool IsPlayingOriginal { get; private set; }
    internal TimeSpan? Position => IsPlayingOriginal && _player.NaturalDuration.HasTimeSpan
        ? _player.Position : null;
    internal event Action<bool>? OriginalPlaybackChanged;

    internal void PlayOriginal(string source, double start = 0)
    {
        Stop();
        _startSeconds = start;
        SetOriginalPlaying(true);
        _player.Open(new Uri(source));
        _player.Play();
    }

    internal void Seek(double seconds)
    {
        _startSeconds = seconds;
        if (IsPlayingOriginal && _player.NaturalDuration.HasTimeSpan)
            _player.Position = TimeSpan.FromSeconds(seconds);
    }

    internal void Stop()
    {
        _player.Close();
        SetOriginalPlaying(false);
    }

    private void SetOriginalPlaying(bool playing)
    {
        if (IsPlayingOriginal == playing) return;
        IsPlayingOriginal = playing;
        OriginalPlaybackChanged?.Invoke(playing);
    }

    public void Dispose() => Stop();
}
