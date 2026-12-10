using System.Diagnostics;
using System.IO;
using AIHub.Models;
using NAudio.Wave;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeAudio
{
    private readonly Dictionary<LivingArcadeShotVoice, byte[]> _weaponVoices = new();
    private const int WeaponVoiceLimit = 96;
    private long _lastWeaponVoice;

    internal void PlayWeaponVoice(LivingArcadeShotVoice voice)
    {
        if (_disposed || _unavailable || _paused || _effectsVolume <= 0) return;
        try
        {
            var now = Stopwatch.GetTimestamp();
            if (_lastWeaponVoice > 0 && Stopwatch.GetElapsedTime(_lastWeaponVoice, now).TotalSeconds < .040) return;
            _lastWeaponVoice = now;
            if (!_weaponVoices.TryGetValue(voice, out var buffer))
            {
                if (_weaponVoices.Count >= WeaponVoiceLimit) _weaponVoices.Clear();
                buffer = SynthesizeWeaponVoice(voice);
                _weaponVoices.Add(voice, buffer);
            }
            EnsureOutput();
            _mixer!.Add(buffer, false, false);
            if (_output!.PlaybackState != PlaybackState.Playing) _output.Play();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Disable(error); }
    }

    internal static byte[] SynthesizeWeaponVoice(LivingArcadeShotVoice voice)
    {
        var duration = Math.Clamp(voice.Seconds, .045, .34);
        var count = (int)(SampleRate * duration);
        var bytes = new byte[count * 2];
        double phase = 0, filter = 0;
        uint state = 0x318e37a1;
        for (var index = 0; index < count; index++)
        {
            var seconds = (double)index / SampleRate;
            var progress = seconds / duration;
            phase += (voice.EndHz + (voice.StartHz - voice.EndHz) * (1 - progress) * (1 - progress)) / SampleRate;
            var noise = NextNoise(ref state);
            filter = .76 * filter + .24 * noise;
            var angle = phase * Math.Tau;
            var tone = .80 * Math.Sin(angle) + .20 * Math.Sin(angle * 2);
            var envelope = Math.Min(1, seconds / .003) * Math.Pow(1 - progress, 2.4);
            WriteSample(bytes, index, .61 * envelope * (tone * (1 - voice.Noise) + (noise - filter * .34) * voice.Noise));
        }
        return bytes;
    }

    private static byte[] SynthesizeExplosion(string cue)
    {
        const double duration = .78;
        var count = (int)(SampleRate * duration);
        var bytes = new byte[count * 2];
        var distance = cue == "explosion_near" ? 0 : cue == "explosion_mid" ? .55 : 1;
        double low = 0, body = 0, far = 0, phase = 0;
        var smooth = 1 - Math.Exp(-Math.Tau * (760 - distance * 370) / SampleRate);
        uint state = 0x414fc153;
        for (var index = 0; index < count; index++)
        {
            var t = (double)index / SampleRate;
            var noise = NextNoise(ref state);
            low += .048 * (noise - low);
            body += .21 * (noise - body);
            phase += (48 + 104 * Math.Exp(-t / .060)) / SampleRate;
            var attack = (noise - body) * .75 * Math.Exp(-t / .011);
            var rubble = (body - low) * .44 * Math.Exp(-t / .15);
            var boom = (2.12 * low + .30 * Math.Sin(phase * Math.Tau)) * Math.Exp(-t / .15);
            var dry = (attack + rubble + boom) * Math.Min(1, t / .002) * Math.Min(1, (duration - t) / .025);
            far += smooth * (dry - far);
            WriteSample(bytes, index, (.8 - distance * .38) * ((1 - distance) * dry + distance * far));
        }
        return bytes;
    }

    private static byte[] LoadChaoticLaugh()
    {
        using var stream = typeof(LivingArcadeAudio).Assembly.GetManifestResourceStream("AIHub.ArcadeChaoticLaugh")
            ?? throw new InvalidDataException("Arcade laugh asset missing.");
        using var wave = new WaveFileReader(stream);
        if (wave.WaveFormat.SampleRate != SampleRate || wave.WaveFormat.Channels != 1
            || wave.WaveFormat.BitsPerSample != 16 || wave.Length is < 2 or > 220_500)
            throw new InvalidDataException("Arcade laugh asset has invalid PCM format.");
        var buffer = new byte[(int)wave.Length];
        wave.ReadExactly(buffer);
        return buffer;
    }
}
