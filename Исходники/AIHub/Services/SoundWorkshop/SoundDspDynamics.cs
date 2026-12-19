namespace AIHub.Services;

internal static partial class SoundDsp
{
    // Stereo-linked dynamics. The noise control is a soft downward expander
    // for pauses. It deliberately does not attempt separation under singing.
    private static void Envelope(float[] data, int rate, string id, float amount, CancellationToken token)
    {
        bool expander = id == "denoise";
        bool parallel = id == "density";
        float extra = Math.Max(0, amount - 1);
        float mix = Math.Min(1, amount);
        float attack = Response(rate, (expander ? .001 : .006) / (1 + 5 * extra));
        float release = Response(rate, (expander ? .07 : .12) / (1 + 4 * extra));
        float smooth = Response(rate, .002);
        float peak = 0, target = 1, gain = 1;
        float threshold = (parallel ? .055f : .155f) / (1 + 4 * extra);
        float ratio = (parallel ? .78f : .7f) + (parallel ? .2f : .29f) * extra;
        double gate = .0015 + extra * .052;
        float floor = .05f * (1 - extra);
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            float level = Math.Max(Math.Abs(data[i]), Math.Abs(data[i + 1]));
            peak = Interpolate(peak, level, level > peak ? attack : release);
            if ((i & 31) == 0)
            {
                if (expander)
                    target = Interpolate(1, floor + (1 - floor) * SmoothStep((peak - gate) / .012), mix);
                else
                {
                    float reduction = MathF.Pow(threshold / Math.Max(peak, threshold), ratio);
                    target = parallel
                        ? Interpolate(1, reduction * (2.45f + 6 * extra), mix * (.68f + .32f * extra))
                        : Interpolate(1, reduction, mix);
                }
            }
            gain = Interpolate(gain, target, smooth);
            data[i] *= gain;
            data[i + 1] *= gain;
        }
    }

    private static void DynamicBand(float[] data, int rate, string id, float amount, CancellationToken token)
    {
        bool bass = id == "plosive";
        bool air = id == "breath";
        bool breaths = id == "breaths";
        float extra = Math.Max(0, amount - 1);
        float mix = Math.Min(1, amount), depth = .88f + .12f * extra;
        double hz = bass ? 115 : breaths ? 1950 : air ? 5700 : 4150;
        hz *= bass ? 1 + extra : 1 - .5 * extra;
        float split = Response(rate, 1 / (2 * Math.PI * Math.Min(hz, rate * .35)));
        float follow = Response(rate, breaths ? .015 : bass ? .005 : .002);
        float attack = Response(rate, breaths ? .018 : .001);
        float release = Response(rate, bass ? .042 : .024);
        float lowL = 0, lowR = 0, total = 0, band = 0, gain = 0;
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            ref float l = ref data[i];
            ref float r = ref data[i + 1];
            lowL = Interpolate(lowL, l, split);
            lowR = Interpolate(lowR, r, split);
            if ((i & 255) == 0)
            {
                // Avoid subnormal tails in quiet or silent intervals.
                if (Math.Abs(lowL) < 1e-20f) lowL = 0;
                if (Math.Abs(lowR) < 1e-20f) lowR = 0;
                if (gain < 1e-20f) gain = 0;
                if (total < 1e-30f) total = 0;
                if (band < 1e-30f) band = 0;
            }
            float x = bass ? lowL : l - lowL;
            float y = bass ? lowR : r - lowR;
            if (air)
            {
                l += x * amount * 2;
                r += y * amount * 2;
                continue;
            }

            total = Interpolate(total, (l * l + r * r) * .5f, follow);
            band = Interpolate(band, (x * x + y * y) * .5f, follow);
            float fraction = band / (1e-10f + total);
            float target;
            if (breaths)
            {
                // Attenuate only quiet, noise-like regions. Ease off on louder consonants.
                target = SmoothStep((fraction - .27 + .21 * extra) / .34)
                    * SmoothStep((.002 + .02 * extra - total) / (.0018 + .012 * extra));
                x = l;
                y = r;
            }
            else if (bass)
                target = SmoothStep((fraction - .32 + .26 * extra) / .4) * SmoothStep(band * (1 + 8 * extra) / .002);
            else
                target = SmoothStep((fraction - .057 + .05 * extra) / .21) * SmoothStep(band * (1 + 8 * extra) / .00024);

            gain = Interpolate(gain, target, target > gain ? attack : release);
            l -= x * gain * mix * depth;
            r -= y * gain * mix * depth;
        }
    }

    // Only repair isolated one-sample discontinuities much larger than the local slope.
    private static void RepairSpikes(float[] data, float amount, CancellationToken token)
    {
        float threshold = amount <= 1 ? 6 - 4 * amount : 2 - 1.5f * (amount - 1);
        float mix = Math.Min(1, amount);
        for (int i = 4; i < data.Length - 4; i++)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            float before = data[i - 2], after = data[i + 2];
            float slope = Math.Max(Math.Abs(before - data[i - 4]), Math.Abs(after - data[i + 4]));
            float middle = (before + after) * .5f;
            float error = Math.Abs(data[i] - middle);
            if (error > (.012f + slope + Math.Abs(before - after)) * threshold)
                data[i] = Interpolate(data[i], middle, mix);
        }
    }
}
