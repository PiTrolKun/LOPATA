using System.IO;
using System.Text.Json;
using AIHub.Services.GameSounds;

namespace AIHub.Services.ThrowingGames;

internal static partial class ThrowingGameTargetSound
{
    private const int Rate = GameSoundSynthesizer.SampleRate;
    private const int HarmonicCount = 48;
    // Gain measured when matching the levels of the two stand previews.
    private const double ControllerGain = 0.43277777345662094;
    private static readonly Lazy<byte[]> Clip = new(Render);

    internal static byte[] Pcm => Clip.Value;

    internal static bool TryTakeCue(ThrowingGameStandTrial trial, double time, ref bool played)
    {
        if (played || trial.Hit == ThrowingGameStandHit.None ||
            trial.TargetHitTime is not double impactTime || !(time + 1e-8 >= impactTime))
            return false;

        played = true;
        return true;
    }

    private static byte[] Render()
    {
        using var stream = typeof(ThrowingGameTargetSound).Assembly.GetManifestResourceStream("AIHub.ThrowingGames.TargetSound")
            ?? throw new InvalidDataException("Missing target sound profile.");
        var profile = JsonSerializer.Deserialize<VoiceProfile>(stream,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower })
            ?? throw new InvalidDataException("Empty target sound profile.");
        var signal = RenderVoice(profile);
        Filter(signal, FilterKind.HighPass, 310, .71);
        Filter(signal, FilterKind.LowPass, 3400, .71);
        Filter(signal, FilterKind.Peaking, 1430, 2.4, 3.2);
        for (var i = 0; i < signal.Length; i++)
            signal[i] = Math.Tanh(1.7 * signal[i]) * (1 + .12 * Math.Sin(Math.Tau * 113 * i / Rate));
        Filter(signal, FilterKind.LowPass, 3650, .71);
        Fade(signal);

        var pcm = new short[signal.Length];
        for (var i = 0; i < signal.Length; i++)
            pcm[i] = (short)Math.Round(signal[i] * ControllerGain * short.MaxValue);
        return GameSoundSynthesizer.ToBytes(pcm);
    }

    private static double[] RenderVoice(VoiceProfile profile)
    {
        var frames = profile.Frames;
        var centers = profile.BandCentersHz;
        var count = SampleAt(frames[^1].TimeMs);
        var voice = new double[count];
        var carriers = BuildCarriers(centers, count, profile.Seed);
        var jitterNoise = new Noise(profile.Seed - 1);
        var phase = 0.0;
        var jitter = 0.0;
        var shifts = new double[HarmonicCount];
        for (var k = 1; k <= HarmonicCount; k++)
            shifts[k - 1] = Math.Atan(.16 * k);

        var left = BuildEnvelope(frames[0], centers);
        for (var frame = 1; frame < frames.Length; frame++)
        {
            var before = frames[frame - 1];
            var after = frames[frame];
            var start = SampleAt(before.TimeMs);
            var stop = SampleAt(after.TimeMs);
            var right = BuildEnvelope(after, centers);
            var lowPitch = before.PitchHz ?? after.PitchHz ?? 0;
            var highPitch = after.PitchHz ?? lowPitch;
            for (var i = start; i < stop; i++)
            {
                var fraction = (i - start) / (double)(stop - start);
                var time = i / (double)Rate;
                var pitch = Lerp(lowPitch, highPitch, fraction);
                jitter += .12 * (jitterNoise.NextSigned() - jitter);
                pitch *= 1 + .011 * Math.Sin(Math.Tau * 23 * time) + .008 * jitter;
                phase = (phase + Math.Tau * pitch / Rate) % Math.Tau;

                var voiced = 0.0;
                for (var k = 1; k <= HarmonicCount && k * pitch < Rate / 2; k++)
                {
                    var weight = Lerp(left.Harmonics[k - 1], right.Harmonics[k - 1], fraction);
                    if (weight != 0)
                        voiced += weight * Math.Sin(k * phase - shifts[k - 1]);
                }

                var breath = 0.0;
                for (var band = 0; band < carriers.Length; band++)
                    breath += Lerp(left.Bands[band], right.Bands[band], fraction) * carriers[band][i];
                var turbulence = 1 + .11 * Math.Sin(Math.Tau * 61 * time) * Math.Sin(Math.Tau * 17 * time);
                voice[i] = voiced + breath * turbulence;
            }
            left = right;
        }

        Fade(voice);
        return voice;
    }

    private static double[][] BuildCarriers(double[] centers, int count, uint seed)
    {
        var carriers = new double[centers.Length][];
        for (var band = 0; band < centers.Length; band++)
        {
            var noise = new Noise(seed + 197 * (uint)band);
            var samples = new double[count];
            for (var i = 0; i < samples.Length; i++)
                samples[i] = noise.NextSigned();
            Filter(samples, FilterKind.BandPass, centers[band], 4.7);
            var rms = Math.Sqrt(SumSquares(samples) / samples.Length);
            for (var i = 0; i < samples.Length; i++)
                samples[i] /= rms;
            carriers[band] = samples;
        }
        return carriers;
    }

    private static Envelope BuildEnvelope(VoiceFrame frame, double[] centers)
    {
        var harmonics = new double[HarmonicCount];
        var voiced = 0.0;
        if (frame.PitchHz is double pitch)
        {
            voiced = frame.VoicedFraction;
            for (var k = 1; k <= harmonics.Length; k++)
                harmonics[k - 1] = SpectralGain(k * pitch, centers, frame.Bands);
        }

        var bands = new double[centers.Length];
        for (var i = 0; i < bands.Length; i++)
            bands[i] = frame.Bands[i] * Math.Sqrt(centers[i]);
        Normalize(harmonics, frame.Rms * Math.Sqrt(voiced), .5);
        Normalize(bands, frame.Rms * Math.Sqrt(1 - voiced), 1);
        return new(harmonics, bands);
    }

    private static double SpectralGain(double frequency, double[] centers, double[] bands)
    {
        if (frequency < centers[0])
            return bands[0] * frequency / centers[0];
        for (var high = 1; high < centers.Length; high++)
        {
            if (frequency < centers[high])
                return Lerp(bands[high - 1], bands[high],
                    (frequency - centers[high - 1]) / (centers[high] - centers[high - 1]));
        }
        return bands[^1] * Math.Max(0, 1 - (frequency - centers[^1]) / 800);
    }

    private static void Normalize(double[] weights, double level, double energyFactor)
    {
        var energy = Math.Sqrt(SumSquares(weights) * energyFactor);
        if (energy == 0) return;
        var gain = level / energy;
        for (var i = 0; i < weights.Length; i++)
            weights[i] *= gain;
    }

    private static double SumSquares(double[] samples)
    {
        var sum = 0.0;
        foreach (var sample in samples) sum += sample * sample;
        return sum;
    }

    private static void Fade(double[] samples)
    {
        var attack = Math.Round(.008 * Rate);
        var release = Math.Round(.043 * Rate);
        for (var i = 0; i < samples.Length; i++)
            samples[i] *= Math.Min(1, Math.Min(i / attack, (samples.Length - 1 - i) / release));
    }

    private static void Filter(double[] samples, FilterKind kind, double frequency, double q, double gainDb = 0)
    {
        var angle = Math.Tau * frequency / Rate;
        var cosine = Math.Cos(angle);
        var alpha = Math.Sin(angle) / (2 * q);
        var gain = Math.Pow(10, gainDb / 40);
        var (b0, b1, b2, denominatorAlpha) = kind switch
        {
            FilterKind.BandPass => (alpha, 0d, -alpha, alpha),
            FilterKind.HighPass => ((1 + cosine) / 2, -(1 + cosine), (1 + cosine) / 2, alpha),
            FilterKind.LowPass => ((1 - cosine) / 2, 1 - cosine, (1 - cosine) / 2, alpha),
            _ => (1 + alpha * gain, -2 * cosine, 1 - alpha * gain, alpha / gain)
        };
        var a0 = 1 + denominatorAlpha;
        var a1 = -2 * cosine / a0;
        var a2 = (1 - denominatorAlpha) / a0;
        b0 /= a0;
        b1 /= a0;
        b2 /= a0;

        var first = 0.0;
        var second = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            var input = samples[i];
            var output = b0 * input + first;
            first = b1 * input - a1 * output + second;
            second = b2 * input - a2 * output;
            samples[i] = output;
        }
    }

    private static int SampleAt(int ms) => (int)Math.Round(ms * (Rate / 1000d));
    private static double Lerp(double a, double b, double fraction) => a + (b - a) * fraction;

    private enum FilterKind { BandPass, HighPass, LowPass, Peaking }
    private sealed record VoiceProfile(uint Seed, double[] BandCentersHz, VoiceFrame[] Frames);
    private sealed record VoiceFrame(int TimeMs, double Rms, double? PitchHz, double VoicedFraction, double[] Bands);
    private sealed record Envelope(double[] Harmonics, double[] Bands);
}
