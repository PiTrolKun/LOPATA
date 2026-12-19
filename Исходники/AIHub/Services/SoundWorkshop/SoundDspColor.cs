using NAudio.Dsp;

namespace AIHub.Services;

internal static partial class SoundDsp
{
    private static void Tilt(float[] data, int rate, float tilt, CancellationToken token)
    {
        // Past ±100%, move the crossover and cut the opposite band further.
        // Keep the original +8 dB treble / +3.5 dB bass boost ceilings.
        float edge = Math.Clamp(tilt, -1, 1);
        float extra = tilt - edge;
        double crossover = 1350 + (extra > 0 ? 1100 : 950) * (double)extra;
        float a = Response(rate, 1 / (2 * Math.PI * crossover));
        float bass = MathF.Pow(10, -edge * .175f - .8f * Math.Max(0, extra));
        float treble = MathF.Pow(10, edge * .4f + .8f * Math.Min(0, extra));
        float left = 0, right = 0;
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            left = Interpolate(left, data[i], a);
            right = Interpolate(right, data[i + 1], a);
            if (Math.Abs(left) < 1e-20f) left = 0;
            if (Math.Abs(right) < 1e-20f) right = 0;
            data[i] = left * bass + (data[i] - left) * treble;
            data[i + 1] = right * bass + (data[i + 1] - right) * treble;
        }
    }

    private static void Saturate(float[] data, int rate, float amount, CancellationToken token)
    {
        // Parallel soft clipping with two half-step evaluations to soften aliasing.
        float extra = Math.Max(0, amount - 1);
        float gain = 2 + 19 * Math.Min(1, amount);
        float compensation = .245f + .8f / gain;
        float mix = Math.Min(1, amount) * .83f + extra * .17f;
        HardFuzz[]? fuzz = extra > 0 ? [new(rate, extra), new(rate, extra)] : null;
        float tone = Response(rate, .000022);
        Span<float> previous = stackalloc float[2];
        Span<float> smooth = stackalloc float[2];
        previous.Clear();
        smooth.Clear();
        for (int i = 0; i < data.Length; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            int c = i & 1;
            float driven = data[i] * gain;
            float wet = .5f * (Clip((previous[c] + driven) * .5f) + Clip(driven));
            if (fuzz != null) wet = fuzz[c].Mix(previous[c], driven, wet);
            smooth[c] = Interpolate(smooth[c], wet, tone);
            if (Math.Abs(smooth[c]) < 1e-20f) smooth[c] = 0;
            data[i] = Interpolate(data[i], smooth[c] * compensation, mix);
            previous[c] = driven;
        }

        static float Clip(float x) => x / MathF.Sqrt(1 + x * x);
    }

    // Clip relative to a short peak envelope, then restore its soft-limited level.
    // This also distorts quiet singing without pulling up the noise between phrases.
    private sealed class HardFuzz(int rate, float depth)
    {
        private readonly float _decay = MathF.Exp(-1f / (.012f * rate));
        private readonly float _pressure = 1 + depth * (3 + 24 * depth);
        private float _peak;

        internal float Mix(float previous, float current, float soft)
        {
            _peak = Math.Max(Math.Max(Math.Abs(previous), Math.Abs(current)), _peak * _decay);
            if (_peak < 1e-20f) _peak = 0;
            float gain = _pressure / Math.Max(.05f, _peak);
            float limited = .77f * _peak / MathF.Sqrt(1 + _peak * _peak);
            return Interpolate(soft, AverageClip(previous * gain, current * gain) * limited, depth);
        }

        // Integrate the hard clipper along the straight segment between samples
        // to soften aliasing even if both clipping thresholds are crossed at once.
        private static float AverageClip(float a, float b)
        {
            float lo = Math.Min(a, b), hi = Math.Max(a, b);
            if (lo >= 1) return 1;
            if (hi <= -1) return -1;
            if (lo < -1 && hi > 1) return (hi + lo) / (hi - lo);
            if (lo < -1) return -1 + (1 + hi) * (1 + hi) / (2 * (hi - lo));
            if (hi > 1) return 1 - (1 - lo) * (1 - lo) / (2 * (hi - lo));
            return (lo + hi) * .5f;
        }
    }

    private static void Ring(float[] data, int rate, float amount, int startFrame, CancellationToken token)
    {
        double step = 2 * Math.PI * 82 / rate;
        float extra = Math.Max(0, amount - 1);
        float mix = Math.Min(1, amount);
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            double phase = step * ((long)startFrame + i / 2);
            // Inharmonic sidebands increase the metallic sound without extra gain.
            if (extra > 0) phase += 4.5 * extra * Math.Sin(phase * 2.21);
            float mod = Interpolate(1, (float)Math.Sin(phase) * 1.35f, mix);
            data[i] *= mod;
            data[i + 1] *= mod;
        }
    }

    // Shift the smooth spectral envelope without moving the harmonic bins. The
    // gain curve is shared between channels and bounded in gaps between vowels.
    // Two half windows in the dry ring are enough for delay-free overlap-add.
    private static void ShiftEnvelope(float[] data, int rate, float signed, CancellationToken token)
    {
        int power = (int)Math.Round(Math.Log2(rate * .044));
        int size = 1 << power;
        int hop = size / 2;
        int frames = data.Length / 2;
        double scale = Math.Pow(2, signed * .33);
        float minGain = .35f - .24f * Math.Max(0, Math.Abs(signed) - 1);
        var left = new Complex[size];
        var right = new Complex[size];
        var window = new float[size];
        var dry = new float[size * 2];
        var overlap = new float[hop * 2];
        var energy = new double[hop + 2];
        var envelope = new double[hop + 1];
        var widths = new int[hop + 1];
        for (int j = 0; j < size; j++) window[j] = (float)Math.Sin((j + .5) * Math.PI / size);
        for (int k = 0; k <= hop; k++) widths[k] = (int)Math.Round(size * 175.0 / rate + k * .055);

        for (int start = -hop; start < frames; start += hop)
        {
            token.ThrowIfCancellationRequested();
            Array.Copy(dry, size, dry, 0, size);
            int next = start + hop;
            int count = 2 * Math.Clamp(frames - next, 0, hop);
            if (count > 0) Array.Copy(data, 2 * next, dry, size, count);
            Array.Clear(dry, size + count, size - count);
            for (int j = 0; j < size; j++)
            {
                left[j] = new Complex { X = dry[j * 2] * window[j] };
                right[j] = new Complex { X = dry[j * 2 + 1] * window[j] };
            }
            FastFourierTransform.FFT(true, power, left);
            FastFourierTransform.FFT(true, power, right);
            for (int k = 0; k <= hop; k++)
                energy[k + 1] = energy[k] + Power(left[k]) + Power(right[k]);
            double floor = energy[hop + 1] * 1e-6 + 1e-14;
            for (int k = 0; k <= hop; k++)
            {
                int lo = Math.Max(0, k - widths[k]), hi = Math.Min(hop + 1, k + widths[k] + 1);
                envelope[k] = (energy[hi] - energy[lo]) / (hi - lo) + floor;
            }
            int top = Math.Min(hop - 1, (int)(8000L * size / rate));
            for (int k = 1; k < top; k++)
            {
                double position = Math.Min(k / scale, hop - 1);
                int bin = (int)position;
                double target = envelope[bin] + (envelope[bin + 1] - envelope[bin]) * (position - bin);
                double hz = k * (double)rate / size;
                float mix = SmoothStep((hz - 110) / 220) * SmoothStep((top - k) * 3.2 / top);
                float gain = Interpolate(1, Math.Clamp((float)Math.Sqrt(target / envelope[k]), minGain, 2.8f), mix);
                Multiply(ref left[k], gain);
                Multiply(ref left[size - k], gain);
                Multiply(ref right[k], gain);
                Multiply(ref right[size - k], gain);
            }
            FastFourierTransform.FFT(false, power, left);
            FastFourierTransform.FFT(false, power, right);
            for (int j = 0; j < hop; j++)
            {
                int dst = start + j;
                if (dst >= 0 && dst < frames)
                {
                    data[2 * dst] = overlap[j * 2] + left[j].X * window[j];
                    data[2 * dst + 1] = overlap[j * 2 + 1] + right[j].X * window[j];
                }
                overlap[j * 2] = left[j + hop].X * window[j + hop];
                overlap[j * 2 + 1] = right[j + hop].X * window[j + hop];
            }
        }

        static double Power(Complex v) => v.X * v.X + v.Y * v.Y;
        static void Multiply(ref Complex v, float gain)
        {
            v.X *= gain;
            v.Y *= gain;
        }
    }
}
