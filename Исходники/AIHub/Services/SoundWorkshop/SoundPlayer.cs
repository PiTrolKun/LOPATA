using NAudio.Wave;

namespace AIHub.Services;

internal enum SoundMonitor { Together, Voice, Music, Source }

internal sealed class WorkshopPlayer(SoundTake take) : ISampleProvider, IDisposable
{
    const int Rate = SoundWorkshopAudio.Rate;
    readonly object _gate = new();
    WaveOutEvent? _output;
    int _position, _offset;
    bool _playing;
    float _wet, _gain = 1;
    SoundMix _levels = SoundMix.Default;
    SoundPreview? _preview, _next;
    (int Start,int End)? _loop;
    int? _stopAt;
    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(Rate,2);
    internal int Position { get { lock (_gate) return _position; } set { lock (_gate) { _stopAt=null; _position = Math.Clamp(value,take.Start(_offset),take.End(_offset)); } } }
    internal int? StopAt { set { lock (_gate) _stopAt=value; } }
    internal bool Playing { get { lock (_gate) return _playing; } }
    internal int Offset { set { lock (_gate) { _offset = value; Position = _position; } } }
    internal (int Start,int End)? Loop { set { lock (_gate) _loop = value; } }
    internal SoundPreview? Preview { set { lock (_gate) _next = value; } }
    internal SoundMix Levels { set { lock (_gate) _levels = value; } }
    internal volatile SoundMonitor Monitor;
    internal volatile bool Before, Match;

    internal void Toggle()
    {
        if (_output == null)
        {
            var device = new WaveOutEvent { DesiredLatency = 60, NumberOfBuffers = 3 };
            try { device.Init(this.ToWaveProvider()); device.Play(); _output = device; }
            catch { device.Dispose(); throw; }
        }
        TogglePlayback();
    }

    internal void TogglePlayback()
    {
        lock (_gate)
        {
            if (_position >= take.End(_offset)) _position = take.Start(_offset);
            _playing = !_playing;
        }
    }

    internal void Pause() { lock (_gate) _playing = false; }

    public int Read(float[] buffer, int offset, int count)
    {
        lock (_gate)
        {
            int end = take.End(_offset);
            var mode = Monitor;
            bool before = Before;
            var levels = before || mode == SoundMonitor.Source ? SoundMix.Default : _levels;
            for (int i = offset; i < offset+count; i+=2)
            {
                if (_playing && _loop is { } loop && (_position >= loop.End || _position < loop.Start))
                    _position = loop.Start;
                if (_position >= end || (_loop==null && _position>=_stopAt)) { _playing=false; _stopAt=null; }
                if (!_playing) { buffer[i] = buffer[i+1] = 0; continue; }

                int f = _position++;
                if (_wet == 0) _preview = _next;
                var wet = _preview;
                bool inRange = wet != null && f >= wet.Start && f < wet.End;
                float target = !before && inRange && wet == _next ? 1 : 0;
                if (target > 0 && wet != null && wet.End < take.Voice.Length/2)
                    target = Math.Min(1, (wet.End-f)/441f);
                _wet += Math.Clamp(target-_wet, -1/441f, 1/441f);
                _gain += Math.Clamp((Match && wet != null ? wet.Match : 1)-_gain, -.001f, .001f);
                var (voiceGain, musicGain) = levels.GainsAt(f);
                for (int ch=0; ch<2; ch++)
                {
                    int vi = f*2+ch, mi = (f-_offset)*2+ch;
                    float voice = (uint)vi < take.Voice.Length ? take.Voice[vi] : 0;
                    if (inRange && wet != null)
                        voice += (wet.Samples[vi-wet.Start*2]*_gain-voice)*_wet;
                    float music = (uint)mi < take.Music.Length ? take.Music[mi] : 0;
                    voice *= voiceGain;
                    music *= musicGain;
                    float sample = mode switch
                    {
                        SoundMonitor.Music => music,
                        SoundMonitor.Voice => voice,
                        SoundMonitor.Source => take.Mix is { } mix && (uint)vi < mix.Length ? mix[vi] : 0,
                        _ => voice+music
                    };
                    buffer[i+ch] = Math.Clamp(sample,-1,1);
                }
            }
        }
        return count;
    }

    public void Dispose() { Pause(); _output?.Dispose(); _output = null; }
}
