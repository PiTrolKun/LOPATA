namespace AIHub.Services;

internal static partial class SoundDsp
{
    // Use the source clock for all oscillators, including partial renders and repeated phrases.
    private static double PeriodFrames(int rate, SoundEffect effect)
    {
        double beats = effect.Period;
        if (!double.IsFinite(beats) || !double.IsFinite(effect.Bpm))
            throw new ArgumentOutOfRangeException(nameof(effect));
        var tempo = SoundTool.TempoRange;
        return rate * 60d / Math.Clamp(effect.Bpm, tempo.Min, tempo.Max) *
            Math.Clamp(beats, .25, effect.Id == "pingpong" ? 1 : 8);
    }

    private static void Modulate(float[] data, int rate, SoundEffect effect, float depth, int start, CancellationToken token)
    {
        double step = Math.Tau / PeriodFrames(rate, effect);
        float extra = Math.Clamp(depth - 1, 0, 1);
        depth = Math.Min(1, depth);
        float mix = .43f * depth + .06f * extra;
        double sweep = .0012 * extra;
        bool sharpen = extra > 0 && effect.Id is "tremolo" or "autopan";
        int size = rate / 100 + 4;
        float[] line = effect.Id == "flanger" ? new float[size * 2] : [];
        Span<float> state = stackalloc float[extra > 0 ? 16 : 8];
        state.Clear();
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            float lfo = (float)Math.Sin((start + .5 * i) * step);
            if (sharpen)
            {
                // Past full depth move towards a square wave with rounded edges.
                // The short ramp avoids a discontinuity at the channel / gate switch.
                float t = Math.Clamp(lfo * (1 + 9 * extra), -1, 1);
                lfo = Math.Clamp(Interpolate(lfo, t * (1.5f - .5f * t * t), extra), -1, 1);
            }
            switch (effect.Id)
            {
                case "tremolo":
                    float gain = 1 - depth * (.5f - .5f * lfo);
                    data[i] *= gain;
                    data[i + 1] *= gain;
                    break;
                case "autopan":
                    float balance = lfo * depth;
                    data[i] *= MathF.Sqrt(1 - balance);
                    data[i + 1] *= MathF.Sqrt(1 + balance);
                    break;
                case "flanger":
                    int head = i / 2 % size;
                    // Expand the sweep to 0.3–9.5 ms without crossing zero delay.
                    double tap = head - rate * (.0037 + sweep + (.0034 + sweep) * lfo);
                    if (tap < 0) tap += size;
                    int first = (int)tap;
                    int next = (first + 1) % size;
                    for (int c = 0; c < 2; c++)
                    {
                        line[2 * head + c] = data[i + c];
                        float delayed = Interpolate(line[first * 2 + c], line[next * 2 + c], (float)(tap - first));
                        data[i + c] = Interpolate(data[i + c], delayed, mix);
                    }
                    break;
                case "phaser":
                    // Fade in four more all-pass sections above 100% for a denser sweep.
                    double g = Math.Tan(Math.PI * 600 * Math.Pow(4, lfo) / rate);
                    float k = (float)((g - 1) / (g + 1));
                    for (int c = 0; c < 2; c++)
                    {
                        float x = data[i + c], fourth = 0;
                        for (int p = c; p < state.Length; p += 2)
                        {
                            float y = k * x + state[p];
                            state[p] = x - k * y;
                            x = y;
                            if (p / 2 == 3) fourth = x;
                        }
                        if (extra > 0) x = Interpolate(fourth, x, extra);
                        data[i + c] = Interpolate(data[i + c], x, mix);
                    }
                    break;
            }
        }
    }

    private const int Repeats = 4;
    private static double RepeatInterval(int rate, SoundEffect effect)
    {
        double frames = PeriodFrames(rate, effect);
        // Existing presets use integer BPM and rounded taps. Fractional tempos
        // need sub-sample delays so small adjustments reach the audio.
        return effect.Bpm == Math.Truncate(effect.Bpm) ? Math.Round(frames) : frames;
    }

    internal static int RepeatTail(int rate, SoundEffect effect) =>
        (int)Math.Ceiling(Repeats * RepeatInterval(rate, effect));

    private static void PingPong(float[] data, int rate, SoundEffect effect, float amount, CancellationToken token)
    {
        double interval = RepeatInterval(rate, effect);
        var line = new float[RepeatTail(rate, effect) + 1];
        Span<int> offsets = stackalloc int[Repeats];
        Span<float> fractions = stackalloc float[Repeats];
        for (int j = 0; j < Repeats; j++)
        {
            double frames = interval * (j + 1);
            offsets[j] = (int)frames;
            fractions[j] = (float)(frames - offsets[j]);
        }
        // Beyond 100% let the later, more widely panned repeats come forward.
        float extra = Math.Clamp(amount - 1, 0, 1);
        float direct = 1 - .30f * extra;
        float first = .78f * Math.Min(1, amount) * (1 - .12f * extra);
        float decay = .52f + .25f * extra;
        float bleed = .16f * (1 - extra);
        float env = 0;
        float attack = Response(rate, .004), release = Response(rate, .10);
        for (int f = 0; f < data.Length / 2; f++)
        {
            if ((f & 8191) == 0) token.ThrowIfCancellationRequested();
            int i = 2 * f;
            float peak = Math.Max(Math.Abs(data[i]), Math.Abs(data[i + 1]));
            env = Interpolate(env, peak, peak > env ? attack : release);
            int head = f % line.Length;
            line[head] = (data[i] + data[i + 1]) * .5f;
            data[i] *= direct;
            data[i + 1] *= direct;
            // Keep consonants clear while the next phrase is sung. Finite taps give a precise preview preroll.
            float gain = first / (1 + 8 * env);
            for (int j = 0; j < Repeats; j++)
            {
                int p = head - offsets[j];
                if (p < 0) p += line.Length;
                float tap = line[p];
                if (fractions[j] > 0) tap = Interpolate(tap, line[p == 0 ? line.Length - 1 : p - 1], fractions[j]);
                tap *= gain;
                data[i + (j & 1)] += tap;
                data[i + 1 - (j & 1)] += tap * bleed;
                gain *= decay;
            }
        }
    }

    private static void ShapeAttack(float[] data, int rate, float amount, CancellationToken token)
    {
        float fast = 0, slow = 0;
        float rise = Response(rate, .001), fall = Response(rate, .018);
        float bodyRise = Response(rate, .035), bodyFall = Response(rate, .08);
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            float peak = Math.Max(Math.Abs(data[i]), Math.Abs(data[i + 1]));
            fast = Interpolate(fast, peak, peak > fast ? rise : fall);
            slow = Interpolate(slow, peak, peak > slow ? bodyRise : bodyFall);
            float onset = Math.Max(0, fast - slow) / (fast + .006f);
            // A second attenuation stage softens onsets further without reversing polarity.
            float gain = 1 + .85f * Math.Max(-1, amount) * onset;
            if (amount < -1) gain *= 1 - Math.Min(1, -1 - amount) * onset;
            data[i] *= gain;
            data[i + 1] *= gain;
        }
    }
}
