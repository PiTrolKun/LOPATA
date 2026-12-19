namespace AIHub.Services;

internal static partial class SoundDsp
{
    private static void Repair(float[] stereo, int sampleRate, string id, float amount, CancellationToken token)
    {
        if (amount <= 0) return;
        switch (id)
        {
            case "hum50":
            case "hum60":
                int mains = id == "hum50" ? 50 : 60;
                for (int harmonic = 1; harmonic <= 4; harmonic++)
                    RemoveHum(stereo, sampleRate, mains * harmonic, Math.Min(amount, 1), token);
                if (amount > 1)
                    for (int harmonic = 5; harmonic <= 10; harmonic++)
                        RemoveHum(stereo, sampleRate, mains * harmonic, amount - 1, token);
                break;
            case "lowcut":
                RemoveRumble(stereo, sampleRate, amount, token);
                break;
            case "peaks":
                LimitPeaks(stereo, sampleRate, amount, token);
                break;
            case "declip":
                RoundClippedPeaks(stereo, sampleRate, amount, token);
                break;
            default:
                throw new NotSupportedException(id);
        }
    }

    // Subtract a narrow band in each direction. The reverse pass cancels the phase shift
    // and the two centre gains multiply to (1 - amount). Keep the filter states in double.
    private static void RemoveHum(float[] data, int rate, int hz, float amount, CancellationToken token)
    {
        double angle = 2 * Math.PI * hz / rate;
        double alpha = Math.Sin(angle) * 1.8 / hz; // 3.6 Hz bandwidth, independent of harmonic
        double b = alpha / (1 + alpha), a1 = 2 * Math.Cos(angle) / (1 + alpha);
        double a2 = (1 - alpha) / (1 + alpha);
        double depth = 1 - Math.Sqrt(1 - amount);
        int frames = data.Length / 2;
        // A 100 ms period contains a whole number of cycles for both mains frequencies.
        int warmup = (int)Math.Min(3, frames * 10L / rate) * rate / 10;
        for (int direction = 1; direction >= -1; direction -= 2)
        for (int channel = 0; channel < 2; channel++)
        {
            int first = direction == 1 ? channel : data.Length - 2 + channel;
            double x1 = data[first], x2 = x1, y1 = 0, y2 = 0;
            for (int frame = -warmup; frame < frames; frame++)
            {
                if ((frame & 8191) == 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (Math.Abs(y1) + Math.Abs(y2) < 1e-25) y1 = y2 = 0;
                }
                int i = first + direction * 2 * (frame < 0 ? frame + warmup : frame);
                double x = data[i];
                double y = b * (x - x2) + a1 * y1 - a2 * y2;
                x2 = x1; x1 = x; y2 = y1; y1 = y;
                if (frame >= 0) data[i] = (float)(x - depth * y);
            }
        }
    }

    // First-order high-pass in both directions. Initialise at the boundary level to
    // remove a constant offset from the very first frame without a startup click.
    private static void RemoveRumble(float[] data, int rate, float amount, CancellationToken token)
    {
        double cutoff = 30 * Math.Pow(8, Math.Max(0, amount - 1));
        double k = Math.Tan(Math.PI * cutoff / rate);
        double b = k / (1 + k), a = (1 - k) / (1 + k);
        double depth = 1 - Math.Sqrt(1 - Math.Min(1, amount));
        for (int direction = 1; direction >= -1; direction -= 2)
        for (int channel = 0; channel < 2; channel++)
        {
            int first = direction == 1 ? channel : data.Length - 2 + channel;
            double previous = data[first], low = previous;
            for (int i = first; (uint)i < (uint)data.Length; i += direction * 2)
            {
                if ((i & 16382) == 0)
                {
                    token.ThrowIfCancellationRequested();
                    if (Math.Abs(low) < 1e-25) low = 0;
                }
                double x = data[i];
                low = b * (x + previous) + a * low;
                previous = x;
                data[i] = (float)(x - depth * low);
            }
        }
    }

    // Stereo-linked lookahead. Compute the attack backwards in bounded blocks, then
    // let the attenuation recover forwards. Neither channel is delayed or boosted.
    private static void LimitPeaks(float[] data, int rate, float amount, CancellationToken token)
    {
        const int block = 4096;
        float scale = MathF.Pow(.125f, Math.Max(0, amount - 1));
        float knee = .72f * scale, room = .16f * scale;
        amount = Math.Min(1, amount);
        int ahead = Math.Max(1, rate * 6 / 1000);
        float attack = 1f / ahead, release = 1f / (.070f * rate), current = 0;
        Span<float> envelope = stackalloc float[block];
        int frames = data.Length / 2;
        for (int start = 0; start < frames; start += block)
        {
            token.ThrowIfCancellationRequested();
            int end = Math.Min(start + block, frames);
            float next = 0;
            for (int f = Math.Min(end + ahead, frames) - 1; f >= start; f--)
            {
                float peak = Math.Max(Math.Abs(data[2 * f]), Math.Abs(data[2 * f + 1]));
                float required = 0;
                if (peak > knee)
                {
                    float excess = peak - knee;
                    float target = knee + room * (excess / (room + excess));
                    required = MathF.Sqrt(Math.Max(0, 1 - target / peak));
                }
                next = Math.Max(required, next - attack);
                if (f < end) envelope[f - start] = next;
            }
            for (int f = start; f < end; f++)
            {
                current = Math.Max(envelope[f - start], current - release);
                float gain = 1 - amount * current * current;
                data[2 * f] *= gain;
                data[2 * f + 1] *= gain;
            }
        }
    }

    // Only short, flat, high-level plateaus with two sloping shoulders are candidates.
    // Reconstruct a rounded crest with two monotone Hermite arcs. Full-scale plateaus
    // cannot grow, so also use a small part of each shoulder to soften the corners.
    private static void RoundClippedPeaks(float[] data, int rate, float amount, CancellationToken token)
    {
        float extra = Math.Max(0, amount - 1);
        int maxLength = (int)(rate * (3 + 6 * extra) / 1000);
        float minimum = .4f - .3f * extra;
        float tolerance = .000003f + .00075f * extra;
        amount = Math.Min(1, amount);
        for (int channel = 0; channel < 2; channel++)
        {
            int i = channel;
            while (i < data.Length)
            {
                if ((i & 16382) == 0) token.ThrowIfCancellationRequested();
                int first = i;
                float flat = data[i];
                i += 2;
                float height = Math.Abs(flat);
                if (height < minimum) continue;
                while (i < data.Length && Math.Abs(data[i] - flat) <= tolerance)
                {
                    if ((i & 16382) == 0) token.ThrowIfCancellationRequested();
                    i += 2;
                }
                int count = (i - first) / 2;
                if (count < 3 || count > maxLength || first < 4 || i + 2 >= data.Length) continue;
                int left = first - 2, right = i;
                float sign = MathF.Sign(flat);
                float rise = height - sign * data[left], fall = height - sign * data[right];
                if (Math.Min(rise, fall) < .00004f || Math.Max(rise, fall) > height * .35f) continue;
                if (sign * data[left - 2] >= sign * data[left] || sign * data[right + 2] >= sign * data[right]) continue;

                int reach = Math.Min(count / 2, rate / 1000);
                for (int n = 0; n < reach && left >= 4 && sign * data[left - 2] > height * .5f &&
                    sign * data[left - 2] < sign * data[left] && sign * data[left - 4] < sign * data[left - 2]; n++) left -= 2;
                for (int n = 0; n < reach && right + 4 < data.Length && sign * data[right + 2] > height * .5f &&
                    sign * data[right + 2] < sign * data[right] && sign * data[right + 4] < sign * data[right + 2]; n++) right += 2;

                float headroom = Math.Max(0, 1 - height);
                float crest = height + Math.Min(headroom, Math.Min(height * .2f, (rise + fall) * count / 8));
                int middle = first + count - 1;
                Arc(left, 2);
                Arc(right, -2);

                void Arc(int edge, int step)
                {
                    float length = (middle - edge) / (float)step;
                    float low = sign * data[edge];
                    float slope = Math.Clamp((low - sign * data[edge - step]) * length, 0, 2 * (crest - low));
                    for (int n = 1; n <= length; n++)
                    {
                        if (step < 0 && n == length) break; // centre sample already written
                        float t = n / length;
                        float estimate = low + (crest - low) * SmoothStep(t) + slope * t * (1 - t) * (1 - t);
                        int j = edge + step * n;
                        data[j] = Interpolate(data[j], sign * estimate, amount);
                    }
                }
            }
        }
    }
}
