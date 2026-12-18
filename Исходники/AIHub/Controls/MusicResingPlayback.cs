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
    internal bool ThroughEnd { get; set; }
    internal double End => ThroughEnd && _audio.IsReady ? _audio.Duration.TotalSeconds : Range.End;
    internal double Position => _opening ? _seek : _audio.Position.TotalSeconds;
    internal double TrackPosition => MapTail(Position, End, Range.End);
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
            if (Position < Range.Start || Position >= End)
                Seek(Math.Max(0, Range.Start - PreviewMargin));
            if (_audio.IsReady && !_audio.IsPlaying) _audio.Toggle();
        }
        Changed?.Invoke();
    }

    private double PreviewMargin => Loop ? 1.5 : 0;

    // The selection uses the original clock. A regenerated ending may run longer or shorter.
    internal void SeekFromTrack(double position) => Seek(MapTail(position, Range.End, End));

    private double MapTail(double position, double fromEnd, double toEnd) =>
        !ThroughEnd || position <= Range.Start || fromEnd <= Range.Start || fromEnd == toEnd
            ? position
            : Range.Start + (position - Range.Start) / (fromEnd - Range.Start) * (toEnd - Range.Start);

    private void Seek(double position)
    {
        _seek = position;
        _audio.Seek(TimeSpan.FromSeconds(position));
        Changed?.Invoke();
    }

    private void Tick(object? sender, EventArgs e)
    {
        if (!_audio.IsReady || !_play) return;
        var end = Math.Min(_audio.Duration.TotalSeconds, End + PreviewMargin);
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
