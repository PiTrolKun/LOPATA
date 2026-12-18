using System.Diagnostics;
using AIHub.Services;
using System.Windows.Threading;
using NAudio.Wave;

namespace AIHub.Controls;

/// <summary>Plays only complete PCM frames. The generation worker never waits for the audio device.</summary>
internal sealed class MusicFlashPreview(Dispatcher dispatcher, Action<string> status, double volume) : IMusicAudioContinuation
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly MusicFlashPcmQueue _sound = new();
    private WaveOutEvent? _output;
    private VolumeWaveProvider16? _volume;
    private MusicFlashReserve _reserve = new();
    private double _level = volume, _target;
    private bool _enabled, _disposed, _buffering, _finished;

    private readonly List<(int Variant, long Start)> _variants = [];
    private long _deviceBase, _trackStart;
    internal bool Attached { get; private set; }
    internal bool HasFollowing => Attached && _sound.BufferedSeconds > 0;
    internal bool StopAfterTrack { get; set; }

    public event Action? Ended;
    public TimeSpan Position => TimeSpan.FromSeconds(Math.Max(0, DeviceByte - _trackStart) /
        (double)_sound.WaveFormat.AverageBytesPerSecond);
    private long DeviceByte
    {
        get {
            try { return _deviceBase + (_output?.GetPosition() ?? 0); }
            catch (Exception) { return -1; } // Device removal must not interrupt generation.
        }
    }

    internal void BeginVariant(int variant)
    {
        if (dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(() => {
            if (!_disposed && !Attached) _variants.Add((variant, _sound.Written));
        });
    }

    private int AudibleIndex()
    {
        if (_disposed || !_enabled || Attached || _output?.PlaybackState != PlaybackState.Playing) return -1;
        var cursor = DeviceByte;
        if (cursor < 0 || cursor >= _sound.Written) return -1;
        return _variants.FindLastIndex(v => v.Start <= cursor);
    }

    internal int? AudibleVariant {
        get {
            var index = AudibleIndex();
            return index < 0 ? null : _variants[index].Variant;
        }
    }

    public bool TryAttach(string wavePath, int variant)
    {
        var index = AudibleIndex();
        if (index < 0 || _variants[index].Variant != variant) return false;
        var start = _variants[index].Start;
        var end = index + 1 < _variants.Count ? _variants[index + 1].Start : _sound.Written;
        WaveFileReader? file = null;
        try {
            file = new WaveFileReader(wavePath);
            if (!_sound.TrySwitch(file, start, end)) return false;
            file = null; // The queue now owns the reader.
            _trackStart = start;
            Attached = true;
            return true;
        }
        catch (Exception) { return false; } // Keep playing the preview if the file cannot be joined.
        finally { file?.Dispose(); }
    }

    public double Volume {
        set {
            _level = Math.Clamp(value, 0, 1);
            if (_volume is not null) _volume.Volume = (float)_level;
        }
    }

    internal bool Enabled {
        set {
            if (_disposed || Attached || _enabled == value) return;
            _enabled = value;
            if (!value) {
                CloseOutput();
                _sound.Clear();
                _buffering = false;
                ResetTiming();
            }
        }
    }

    internal void Push(byte[] pcm, double totalSeconds, bool final)
    {
        if (dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(() => {
            if (_disposed || Attached || _finished) return;
            if (pcm.Length > 0) {
                if (!_sound.Append(pcm, muted: !_enabled)) { Fail(); return; }
                if (!_enabled) return;
                var seconds = pcm.Length / (double)_sound.WaveFormat.AverageBytesPerSecond;
                _target = _reserve.Update(seconds, totalSeconds, _clock.Elapsed.TotalSeconds);
            }
            if (final) ResetTiming();
            TryPlay();
        });
    }

    internal void Finish()
    {
        if (dispatcher.HasShutdownStarted) return;
        dispatcher.BeginInvoke(() => {
            if (_disposed) return;
            _finished = true;
            _target = 0;
            TryPlay();
        });
    }

    private void ResetTiming()
    {
        _clock.Restart();
        _reserve = new();
        _target = 0;
    }

    private void TryPlay()
    {
        if (_disposed || !_enabled || Attached || _output is not null) return;
        var seconds = _sound.BufferedSeconds;
        if (seconds < _target) {
            if (!_buffering) status("Music.Flash.Buffering");
            _buffering = true;
            return;
        }
        if (seconds <= 0) return;
        try {
            _buffering = false;
            _deviceBase = _sound.NextByte;
            _volume = new(_sound) { Volume = (float)_level };
            var output = _output = new WaveOutEvent { DesiredLatency = 180 };
            output.PlaybackStopped += (_, args) => {
                if (dispatcher.HasShutdownStarted) return;
                dispatcher.BeginInvoke(() => {
                    if (!ReferenceEquals(_output, output)) return;
                    if (Attached) {
                        if (args.Exception is not null) status("Music.Flash.PlaybackFailed");
                        var more = args.Exception is null && HasFollowing && !StopAfterTrack;
                        CloseOutput();
                        _sound.CloseFile();
                        Attached = false;
                        Ended?.Invoke();
                        if (more) TryPlay();
                        else Dispose();
                        return;
                    }
                    if (args.Exception is not null) { Fail(); return; }
                    CloseOutput();
                    TryPlay();
                });
            };
            output.Init(_volume);
            output.Play();
            status("Music.Flash.Playing");
        }
        catch (Exception) { Fail(); } // Audio playback errors must not fail the song.
    }

    private void Fail()
    {
        Dispose();
        status("Music.Flash.PlaybackFailed");
    }

    private void CloseOutput()
    {
        var previous = _output;
        _output = null;
        _volume = null;
        try { previous?.Dispose(); }
        catch (Exception) { status("Music.Flash.PlaybackFailed"); }
    }

    public void Dispose()
    {
        _disposed = true;
        CloseOutput();
        _sound.Clear();
    }
}

// Flash sends a decoded window in a burst of 4096-frame packets. Timing packets
// individually would lose the long interval between windows and start too early.
internal sealed class MusicFlashReserve
{
    private double _received, _first, _last, _window, _interval, _rate;

    internal double Update(double seconds, double total, double elapsed)
    {
        if (_received == 0) _window = _first = elapsed;
        else if (elapsed - _last >= .35) {
            _interval = elapsed - _window;
            _window = elapsed;
            // Once two windows arrive we can exclude the initial model loading time.
            _rate = _received / (elapsed - _first);
        }
        _last = elapsed;
        _received += seconds;
        var rate = _rate > 0 ? _rate : _received / Math.Max(.001, elapsed);
        var remaining = double.IsFinite(total) && total > 0 ? Math.Max(0, total - _received) : _received;
        // At rate r < 1, remaining / r seconds pass before the tail arrives.
        // Also cover the next gap even when the average decoding speed is high.
        var gap = _interval > 0 ? _interval : Math.Max(2, _first);
        return Math.Max(0, remaining / Math.Max(.001, rate) - remaining) + Math.Min(remaining, gap * 1.1);
    }
}
