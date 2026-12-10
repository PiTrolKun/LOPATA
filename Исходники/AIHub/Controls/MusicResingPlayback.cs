using System.Windows.Threading;
using AIHub.Services;

namespace AIHub.Controls;

internal sealed class MusicResingPlayback : IDisposable
{
    private readonly MusicAudioPlayer _audio = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private string? _selected;
    private bool _play, _opening, _disposed;
    private double _seek;
    internal bool Playing => _play;
    internal bool Loop { get; set; }
    internal MusicResingSpan Range { get; set; }
    internal double Position => _opening ? _seek : _audio.Position.TotalSeconds;
    internal event Action? Changed;
    internal event Action<string>? Failed;

    internal MusicResingPlayback()
    {
        _audio.Changed += AudioChanged;
        _audio.Failed += OnFailed;
        _timer.Tick += Tick;
        _timer.Start();
    }

    internal void Open(string path, double? position = null)
    {
        if (string.Equals(_selected, path, StringComparison.OrdinalIgnoreCase)) return;
        _selected = path;
        _seek = position ?? Position;
        _opening = true;
        _audio.Open(path);
    }

    internal void Toggle()
    {
        if (_play)
        {
            _play = false;
            _audio.Pause();
        }
        else
        {
            _play = true;
            if (Position < Range.Start || Position >= Range.End)
                Seek(Math.Max(0, Range.Start - PreviewMargin));
            if (_audio.IsReady && !_audio.IsPlaying) _audio.Toggle();
        }
        Changed?.Invoke();
    }

    private double PreviewMargin => Loop ? 1.5 : 0;
    internal void Seek(double position)
    {
        _seek = position;
        _audio.Seek(TimeSpan.FromSeconds(position));
        Changed?.Invoke();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (!_audio.IsReady || !_play) return;
        var end = Math.Min(_audio.Duration.TotalSeconds, Range.End + PreviewMargin);
        if (!_audio.IsPlaying || Position >= end)
        {
            if (Loop)
            {
                Seek(Math.Max(0, Range.Start - PreviewMargin));
                if (!_audio.IsPlaying) _audio.Toggle();
            }
            else
            {
                _play = false;
                _audio.Pause();
                Seek(end);
            }
        }
        Changed?.Invoke();
    }

    private void AudioChanged()
    {
        if (_opening && _audio.IsReady)
        {
            _opening = false;
            _audio.Seek(TimeSpan.FromSeconds(_seek));
            if (_play && !_audio.IsPlaying) _audio.Toggle();
        }
        Changed?.Invoke();
    }

    private void OnFailed(string reason)
    {
        _play = _opening = false;
        Failed?.Invoke(reason);
        Changed?.Invoke();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= Tick;
        _audio.Changed -= AudioChanged;
        _audio.Failed -= OnFailed;
        _audio.Dispose();
    }
}
