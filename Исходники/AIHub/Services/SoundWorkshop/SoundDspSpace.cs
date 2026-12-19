namespace AIHub.Services;

internal static partial class SoundDsp
{
    // Fractional taps share one dry delay line so additional voices cannot feed back.
    private static void Voices(float[] data, int rate, float amount, bool choir, int startFrame, CancellationToken token)
    {
        int length = rate / 16;
        var line = new float[length * 2];
        int voices = choir ? 4 : 1;
        // Above 100% spread the tuning of the voices instead of stacking louder copies.
        // The longest tap is 48 + 8 ms, within the 62.5 ms delay line.
        float mix = Math.Min(amount, 1) * (choir ? .36f : .78f);
        double depth = rate * (choir ? .004 : .002) * Math.Max(1, amount);
        double step = 2 * Math.PI / rate;
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            int head = i / 2 % length;
            for (int c = 0; c < 2; c++)
            {
                ref float sample = ref data[i + c];
                line[head * 2 + c] = sample;
                float sum = 0;
                for (int j = 0; j < voices; j++)
                {
                    double phase = (startFrame + i * .5) * step * (.37 + j * .11 + c * .04) + j * 2 + c * 2.4;
                    double tap = head - rate * (.016 + .009 * j + .005 * c) + depth * Math.Sin(phase);
                    if (tap < 0) tap += length;
                    int first = (int)tap;
                    int next = (first + 1) % length;
                    sum += Interpolate(line[first * 2 + c], line[next * 2 + c], (float)(tap - first));
                }
                sample = (sample + sum * mix) / MathF.Sqrt(1 + voices * mix * mix);
            }
        }
    }

    private static void Echo(float[] data, int rate, float amount, CancellationToken token)
    {
        int delay = (int)(rate * .315) * 2;
        var line = new float[delay];
        float a = Response(rate, .000046);
        float left = 0, right = 0;
        // Move the listener towards the reflections without extending the preview tail.
        float extra = Math.Max(0, amount - 1);
        float direct = 1 - .38f * extra;
        float reflections = Math.Min(amount, 1) + extra * .30f;
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            int pos = i % delay;
            left = Interpolate(left, line[pos + 1], a);
            right = Interpolate(right, line[pos], a);
            if (Math.Abs(left) < 1e-20f) left = 0;
            if (Math.Abs(right) < 1e-20f) right = 0;
            line[pos] = data[i] + left * .42f;
            line[pos + 1] = data[i + 1] + right * .42f;
            data[i] = direct * data[i] + left * reflections * .72f;
            data[i + 1] = direct * data[i + 1] + right * reflections * .72f;
        }
    }

    private static void Room(float[] data, int rate, float amount, CancellationToken token)
    {
        // Four mutually coupled, damped delay lines. The normalized Hadamard matrix
        // preserves energy before attenuation and decorrelates the stereo returns.
        var a = new float[(int)(rate * .02323)];
        var b = new float[(int)(rate * .02977)];
        var c = new float[(int)(rate * .03717)];
        var d = new float[(int)(rate * .04339)];
        float x = 0, y = 0, z = 0, w = 0;
        float damping = Response(rate, .00005);
        // The four sums below have a matrix gain of two. Keep the loop gain
        // below unity at every setting and increase the wet/direct ratio instead.
        float feedback = .36f + .07f * Math.Min(amount, 1);
        float extra = Math.Max(0, amount - 1);
        float direct = 1 - .5f * extra;
        float reflections = Math.Min(amount, 1) + extra * .32f;
        for (int i = 0; i < data.Length / 2; i++)
        {
            if ((i & 8191) == 0) token.ThrowIfCancellationRequested();
            int ia = i % a.Length, ib = i % b.Length, ic = i % c.Length, id = i % d.Length;
            x = Interpolate(x, a[ia], damping);
            y = Interpolate(y, b[ib], damping);
            z = Interpolate(z, c[ic], damping);
            w = Interpolate(w, d[id], damping);
            if (Math.Abs(x) < 1e-20f) x = 0;
            if (Math.Abs(y) < 1e-20f) y = 0;
            if (Math.Abs(z) < 1e-20f) z = 0;
            if (Math.Abs(w) < 1e-20f) w = 0;
            ref float l = ref data[2 * i];
            ref float r = ref data[2 * i + 1];
            a[ia] = l + feedback * (x + y + z + w);
            b[ib] = r + feedback * (x - y + z - w);
            c[ic] = r + feedback * (x + y - z - w);
            d[id] = l + feedback * (x - y - z + w);
            l = direct * l + (x - z) * reflections * .34f;
            r = direct * r + (w - y) * reflections * .34f;
        }
    }

    private static void StereoField(float[] data, float pan, float width, CancellationToken token)
    {
        pan = Math.Clamp(pan, -1, 1);
        width = Math.Clamp(width, -1, 2);
        // Above 100% keep the side gain at 2x and reduce the centre proportionally.
        float trim = width > 1 ? 2 / (1 + width) : 1;
        float l = MathF.Sqrt(1 - Math.Max(0, pan)) * trim, r = MathF.Sqrt(1 + Math.Min(0, pan)) * trim;
        float low = 0;
        for (int i = 0; i < data.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            float mid = (data[i] + data[i + 1]) * .5f;
            if (width < 0)
            {
                float side = (data[i] - data[i + 1]) * .5f * (1 + width);
                data[i] = mid + side;
                data[i + 1] = mid - side;
                continue;
            }
            // Complementary all-pass side signal also opens up centred mono vocals.
            float shifted = low - .89f * mid;
            low = mid + .89f * shifted;
            if (Math.Abs(low) < 1e-20f) low = 0;
            float spread = width * ((data[i] - data[i + 1]) * .5f + shifted * .38f);
            data[i] = l * (data[i] + spread);
            data[i + 1] = r * (data[i + 1] - spread);
        }
    }
}
