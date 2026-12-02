using System.Buffers.Binary;
using System.Diagnostics;
using System.Windows.Media.Media3D;
using AIHub.Services.GameSounds;
using AIHub.Services.ThrowingGames;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameEffectPlayback : IDisposable
{
    private static readonly WaveFormat MixFormat = WaveFormat.CreateIeeeFloatWaveFormat(GameSoundSynthesizer.SampleRate, 1);
    private readonly MixingSampleProvider _mixer = new(MixFormat) { ReadFully = true };
    private readonly Dictionary<ThrowingGameEffect, float[]> _sounds = [];
    private WaveOutEvent? _output;
    private bool _failed;

    internal void SetClips(IReadOnlyDictionary<ThrowingGameEffect, byte[]> clips)
    {
        _sounds.Clear();
        foreach (var (effect, pcm) in clips)
        {
            var samples = new float[pcm.Length / sizeof(short)];
            for (var i = 0; i < samples.Length; i++)
                samples[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * sizeof(short))) / 32768f;
            _sounds.Add(effect, samples);
        }
    }

    internal void Play(ThrowingGameEffect effect)
    {
        if (_failed || !_sounds.TryGetValue(effect, out var samples)) return;
        try
        {
            if (_output is null)
            {
                _output = new WaveOutEvent { DesiredLatency = 60 };
                _output.Init(_mixer.ToWaveProvider16());
            }
            _mixer.AddMixerInput(new Clip(samples));
            if (_output.PlaybackState != PlaybackState.Playing) _output.Play();
        }
        catch (Exception error) when (error is NAudio.MmException or InvalidOperationException)
        {
            _failed = true;
            Trace.TraceWarning("Throwing game sound effects playback: {0}", error);
            Dispose();
        }
    }

    internal static double? FlybyTime(ThrowingGameLauncherTrial flight, ThrowingGameCameraTimeline timeline,
        ThrowingGameCameraPose release, ThrowingGameCameraPose mid, ThrowingGameCameraPose landing, double units)
    {
        const double minimumDistanceFromEnds = .12;
        double? closest = null;
        var nearest = .17;
        foreach (var frame in flight.Samples)
        {
            if (frame.Time <= minimumDistanceFromEnds || frame.Time >= flight.Time - minimumDistanceFromEnds) continue;
            var camera = timeline.CameraAt(timeline.ReleaseTime + frame.Time / timeline.Speed, release, mid, landing);
            var position = (Point3D)((Vector3D)frame.Pose.Transform(new Point3D()) * units);
            // Orthographic views are framed around Focus. Camera.Position includes an arbitrary projection offset.
            var distance = (camera.Focus - position).Length / camera.Width;
            if (distance >= nearest) continue;
            nearest = distance;
            closest = frame.Time;
        }
        return closest;
    }

    public void Dispose()
    {
        _output?.Dispose();
        _output = null;
        _mixer.RemoveAllMixerInputs();
    }

    private sealed class Clip(float[] samples) : ISampleProvider
    {
        private int _position;
        public WaveFormat WaveFormat => MixFormat;

        public int Read(float[] buffer, int offset, int count)
        {
            count = Math.Min(count, samples.Length - _position);
            Array.Copy(samples, _position, buffer, offset, count);
            _position += count;
            return count;
        }
    }
}
