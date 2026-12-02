using System.Diagnostics;
using System.IO;
using System.Windows.Media;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameMusicPlayback(bool loop) : IDisposable
{
    private string[] _paths = [];
    private MediaPlayer? _player;
    private int _index;
    private int _failures;
    private double _volume = .25;

    internal string? CurrentPath => _player is null ? null : _paths[_index];
    internal event Action? Changed;
    internal event Action? Failed;

    internal void SetVolume(int volume)
    {
        _volume = Math.Clamp(volume, 0, 100) / 100d;
        if (_player is not null) _player.Volume = _volume;
    }

    internal void Play(ThrowingGameMusicPlaylist playlist)
    {
        SetVolume(playlist.Volume);
        if (CurrentPath is { } current && Array.IndexOf(playlist.Paths, current) is >= 0 and var index)
        {
            _paths = playlist.Paths;
            _index = index;
            _failures = 0;
            return;
        }
        Stop();
        _paths = playlist.Paths;
        if (_paths.Length != 0) Open(0);
    }

    private void Open(int index)
    {
        ClosePlayer();
        for (; _failures < _paths.Length; index = (index + 1) % _paths.Length)
        {
            var path = _paths[index];
            _index = index;
            if (File.Exists(path))
            {
                var player = new MediaPlayer { Volume = _volume };
                _player = player;
                player.MediaOpened += (_, _) =>
                {
                    if (_player != player) return;
                    _failures = 0;
                    player.Play();
                };
                player.MediaEnded += (_, _) =>
                {
                    if (_player != player) return;
                    if (loop) Open((_index + 1) % _paths.Length);
                    else Stop();
                };
                player.MediaFailed += (_, error) =>
                {
                    if (_player != player) return;
                    Trace.TraceWarning("Throwing game music playback: {0}", error.ErrorException);
                    if (loop) { _failures++; Open((_index + 1) % _paths.Length); }
                    else CannotPlay();
                };
                try
                {
                    player.Open(new Uri(Path.GetFullPath(path), UriKind.Absolute));
                    Changed?.Invoke();
                    return;
                }
                catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or NotSupportedException)
                {
                    Trace.TraceWarning("Throwing game music playback: {0}", error);
                    ClosePlayer();
                }
            }
            _failures++;
        }
        CannotPlay();
    }

    private void CannotPlay()
    {
        Stop();
        Failed?.Invoke();
    }

    internal void Stop()
    {
        var active = _player is not null;
        ClosePlayer();
        _paths = [];
        _failures = 0;
        if (active) Changed?.Invoke();
    }

    private void ClosePlayer()
    {
        var previous = _player;
        _player = null;
        previous?.Close();
    }

    public void Dispose() => Stop();
}
