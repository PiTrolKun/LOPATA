using System.Diagnostics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AIHub.Controls;

internal sealed class ScenarioTagPlanetSound : IDisposable
{
    private readonly Hum _source = new();
    private WaveOutEvent? _output;
    private bool _unavailable;

    internal void Follow(double angularSpeed)
    {
        _source.Follow(angularSpeed);
        if (_unavailable || angularSpeed <= Hum.Threshold) return;
        try
        {
            if (_output is null)
            {
                _output = new WaveOutEvent { DesiredLatency = 60 };
                _output.Init(_source.ToWaveProvider16());
            }
            if (_output.PlaybackState == PlaybackState.Stopped) _output.Play();
        }
        catch (Exception error) when (error is NAudio.MmException or InvalidOperationException)
        {
            _unavailable = true;
            Trace.TraceWarning("Tag planet sound playback: {0}", error.Message);
            Dispose();
        }
    }

    public void Dispose()
    {
        _source.Follow(0);
        _output?.Dispose();
        _output = null;
    }

    internal sealed class Hum : ISampleProvider
    {
        internal const double Threshold = .62;
        internal const float MaxAmplitude = .038f;
        private const int SampleRate = 44100;
        private static readonly double Attack = 1 - Math.Exp(-1d / (.085 * SampleRate));
        private static readonly double Release = 1 - Math.Exp(-1d / (.12 * SampleRate));
        private float _target;
        private long _lastUpdate;
        private double _level;
        private double _phase;

        public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SampleRate, 1);

        internal void Follow(double angularSpeed)
        {
            Volatile.Write(ref _target, (float)Math.Clamp((angularSpeed - Threshold) / 3.2, 0, 1));
            Volatile.Write(ref _lastUpdate, Stopwatch.GetTimestamp());
        }

        public int Read(float[] buffer, int offset, int count)
        {
            var last = Volatile.Read(ref _lastUpdate);
            var target = Stopwatch.GetElapsedTime(last).TotalSeconds < .16 ? Volatile.Read(ref _target) : 0;
            if (target == 0 && _level < .001)
            {
                _level = 0;
                return 0;
            }
            for (var index = offset; index < offset + count; index++)
            {
                _level += (target - _level) * (target > _level ? Attack : Release);
                _phase = (_phase + Math.Tau * (52 + 39 * _level) / SampleRate) % Math.Tau;
                var buzz = .55 * Math.Sin(_phase) + .32 * Math.Sin(2 * _phase) + .13 * Math.Sin(4 * _phase);
                buffer[index] = (float)(MaxAmplitude * _level * buzz);
            }
            return count;
        }
    }
}
