namespace AIHub.Services;

internal static partial class SoundDsp
{
    internal readonly record struct PitchPoint(double Hz, double Confidence)
    {
        public double Midi => 69 + 12 * Math.Log2(Hz / 440);
    }

    private readonly record struct PitchControl(double Hz, double ShiftHz, double Wet);

    // Time-synchronous overlap-add. Offset is measured in periods. Keep both channels on
    // the same pair of grains and read ahead by at most one period, with no output delay.
    private static void ChangeVoicing(float[] data, int rate, SoundEffect effect, int startFrame, CancellationToken token)
    {
        int frames = data.Length / 2;
        if (frames < rate / 32) return;
        int hop = rate == 44100 ? 384 : rate / 125;
        var track = TrackPitch(data, rate, hop, token);
        if (effect.Id == "pitch" && Math.Abs(effect.Value) > 12)
            RefinePeriods(data, rate, hop, track, SmoothStep(Math.Abs(effect.Value) - 12), token);
        var controls = Corrections(track, effect, hop / (double)rate, token);
        int guard = rate / 60 + 4;
        var ring = new float[(2 * guard + 4) * 2];
        int filled = 0;
        double phase = 0;
        double vibratoDepth = Math.Clamp(effect.Value / 100, 0, 2);
        bool vibrato = effect.Id == "vibrato";
        bool harmony = effect.Id == "harmony";
        double vibratoRate = 2 * Math.PI * (3.5 + .04 * Math.Clamp(effect.Speed, 0, 200)) / rate;
        for (int block = 0; block * hop < frames; block++)
        {
            token.ThrowIfCancellationRequested();
            var a = controls[block];
            var b = controls[block + 1];
            if (a.Wet <= 0 && b.Wet <= 0)
            {
                phase = 0;
                continue;
            }

            int start = block * hop;
            int stop = Math.Min(frames, start + hop);
            filled = Math.Max(filled, start - guard);
            for (int i = start; i < stop; i++)
            {
                while (filled < frames && filled <= i + guard)
                {
                    int dst = 2 * filled % ring.Length;
                    ring[dst] = data[2 * filled];
                    ring[dst + 1] = data[2 * filled + 1];
                    filled++;
                }

                double t = (i - start) / (double)hop;
                double hz = a.Hz + (b.Hz - a.Hz) * t;
                if (hz < 60) continue;
                double period = rate / hz;
                double delta = vibrato ? hz * .042 * vibratoDepth * Math.Sin((startFrame + i) * vibratoRate) :
                    a.ShiftHz + (b.ShiftHz - a.ShiftHz) * t;
                float mix = (float)(a.Wet + (b.Wet - a.Wet) * t);
                mix *= SmoothStep(Math.Min(i, frames - 1 - i) / period);
                float blend = SmoothStep(phase);
                double first = Math.Min(frames - 1, i + period * phase);
                double second = Math.Max(0, first - period);
                for (int c = 0; c < 2; c++)
                {
                    float wet = Interpolate(Grain(first, c), Grain(second, c), blend);
                    ref float dry = ref data[2 * i + c];
                    dry = harmony ? (dry + mix * wet) / (1 + mix * .5f) : Interpolate(dry, wet, mix);
                }
                phase += delta / rate;
                phase -= Math.Floor(phase);
            }
        }

        float Grain(double position, int channel)
        {
            int frame = (int)position;
            int idx = (frame * 2 + channel) % ring.Length;
            return Interpolate(ring[idx], ring[(idx + 2) % ring.Length], (float)(position - frame));
        }
    }

    // At large shifts even a small period error becomes audible, especially
    // two octaves down. Refine the decimated estimate with a fractional lag
    // fitted to the original signal, fading in over the first new semitone.
    private static void RefinePeriods(float[] data, int rate, int hop, PitchPoint[] track,
        double weight, CancellationToken token)
    {
        int frames = data.Length / 2;
        for (int j = 0; j < track.Length; j++)
        {
            if ((j & 63) == 0) token.ThrowIfCancellationRequested();
            var p = track[j];
            if (p.Confidence < .8) continue;
            double period = rate / p.Hz;
            int lag = (int)Math.Round(period);
            int length = Math.Min(2 * lag, frames - lag - 1);
            if (length <= 0) continue;
            int start = Math.Clamp(j * hop - (length + lag) / 2, 0, frames - length - lag - 1);
            double numerator = 0, denominator = 0;
            int stride = Math.Max(1, length / 96);
            for (int i = start; i < start + length; i += stride)
            {
                int k = i + lag;
                double slope = .5 * (Mono(k + 1) - Mono(k - 1));
                numerator += (Mono(i) - Mono(k)) * slope;
                denominator += slope * slope;
            }
            if (denominator < 1e-12) continue;
            double refined = lag + numerator / denominator;
            if (Math.Abs(refined - period) < period * .01)
                track[j] = p with { Hz = rate / (period + weight * (refined - period)) };
        }

        double Mono(int i) => (double)data[2 * i] + data[2 * i + 1];
    }

    // Estimate a single voice on a decimated copy. Keep the audible signal at full rate.
    internal static PitchPoint[] TrackPitch(ReadOnlySpan<float> stereo, int rate, int hop, CancellationToken token)
    {
        int stride = rate == 44100 ? 6 : Math.Max(1, (int)Math.Round(rate / 6400.0));
        double analysisRate = rate / (double)stride;
        int highLag = (int)Math.Ceiling(analysisRate / 68);
        int lowLag = Math.Max(2, (int)Math.Floor(analysisRate / 1050));
        int size = highLag * 2;
        int frames = stereo.Length / 2;
        var mono = new float[frames / stride];
        for (int j = 0; j < mono.Length; j++)
        {
            if ((j & 4095) == 0) token.ThrowIfCancellationRequested();
            float sum = 0;
            int left = j * stride * 2;
            for (int k = left; k < left + stride * 2; k++) sum += stereo[k];
            mono[j] = sum / (2 * stride);
        }

        var pitches = new PitchPoint[(frames - 1) / hop + 2];
        var diff = new double[highLag + 2];
        for (int j = 0; j < pitches.Length; j++)
        {
            token.ThrowIfCancellationRequested();
            int left = j * hop / stride - (size + highLag) / 2;
            if (mono.Length < size + highLag + 1) break;
            left = Math.Clamp(left, 0, mono.Length - size - highLag - 1);
            // YIN cumulative mean normalized difference. Prefer the shortest
            // convincing period instead of jumping to an octave below the singer.
            double total = 0;
            int best = 0;
            for (int lag = 1; lag <= highLag + 1; lag++)
            {
                float sum = 0;
                for (int k = left; k < left + size; k++)
                {
                    float d = mono[k] - mono[k + lag];
                    sum += d * d;
                }
                total += sum;
                diff[lag] = total > 1e-14 ? sum * lag / total : 1;
                if (lag > lowLag && diff[lag - 1] < .20 && diff[lag] >= diff[lag - 1]
                    && diff[lag - 1] < diff[lag - 2])
                {
                    best = lag - 1;
                    break;
                }
            }

            if (best == 0 || total < size * best * 1e-7) continue;
            // Undo normalization for sub-sample interpolation of the dip.
            double m = total / (best + 1);
            double right = diff[best + 1] * m;
            double mid = diff[best] * (total - right) / best;
            double prior = diff[best - 1] * (total - right - mid) / (best - 1);
            double shift = .5 * (prior - right) / Math.Max(1e-15, prior + right - 2 * mid);
            double hz = analysisRate / (best + Math.Clamp(shift, -.5, .5));
            if (hz is >= 67 and <= 1050)
                pitches[j] = new(hz, SmoothStep((.2 - diff[best]) / .12));
        }
        return pitches;
    }

    private static PitchControl[] Corrections(PitchPoint[] pitches, SoundEffect effect, double seconds, CancellationToken token)
    {
        var result = new PitchControl[pitches.Length];
        double speed = Math.Clamp(effect.Speed, 0, 100) / 100;
        double strength = Math.Clamp(effect.Value, 0, 200) / 100;
        double hold = Math.Max(0, strength - 1);
        int? heldNote = null;
        double heldPitch = 0;
        double slew = 1 - Math.Exp(-seconds / (.002 + .09 * (1 - speed) * (1 - speed)));
        double smoothedTune = 0;
        for (int j = 0; j < result.Length; j++)
        {
            if ((j & 1023) == 0) token.ThrowIfCancellationRequested();
            var p = pitches[j];
            if (p.Confidence == 0)
            {
                smoothedTune = 0;
                heldNote = null;
                continue;
            }
            double wet = p.Confidence;
            double adjustment;
            // Reject isolated or discontinuous detections, especially clicks and consonants.
            var prev = pitches[Math.Max(0, j - 1)];
            var next = pitches[Math.Min(pitches.Length - 1, j + 1)];
            if (Math.Abs(prev.Midi - p.Midi) > 1.8 || Math.Abs(next.Midi - p.Midi) > 1.8)
                wet = 0;
            if (effect.Id == "tune")
            {
                // Correct the centre of slow vibrato, not each oscillation. At maximum
                // speed the analysis neighbourhood shrinks to the current frame.
                int radius = (int)Math.Round((1 - speed) * .096 / seconds);
                double sum = 0;
                double weights = 0;
                for (int k = Math.Max(0, j - radius); k <= Math.Min(result.Length - 1, j + radius); k++)
                {
                    if (pitches[k].Confidence == 0 || Math.Abs(pitches[k].Midi - p.Midi) > 1.2) continue;
                    double w = (radius + 1 - Math.Abs(k - j)) * pitches[k].Confidence;
                    sum += w * pitches[k].Midi;
                    weights += w;
                }

                double centre = sum / weights;
                int target = NearestNote(centre, effect.Key);
                double desired = Math.Min(1, strength) * (target - centre);
                if (wet == 0) smoothedTune = 0;
                smoothedTune += (desired - smoothedTune) * slew;
                adjustment = smoothedTune;
                // Above 100%, blend towards a stable note rather than pushing
                // the singer past it. Hysteresis prevents vibrato near a scale
                // boundary from switching repeatedly between two targets.
                if (hold > 0 && wet > 0)
                {
                    if (heldNote is not { } previous)
                    {
                        heldNote = target;
                        heldPitch = target;
                    }
                    else if (Math.Abs(centre - previous) > Math.Abs(centre - target) + .5 * hold)
                        heldNote = target;
                    heldPitch += (heldNote.Value - heldPitch) * slew;
                    adjustment += hold * (heldPitch - p.Midi - adjustment);
                }
                else heldNote = null;
            }
            else if (effect.Id == "harmony")
            {
                adjustment = effect.Key is >= 0 and <= 23 || IsManualKey(effect.Key)
                    ? DiatonicThird(p.Midi, effect.Key) : 7;
                wet *= strength * .7;
            }
            else adjustment = Math.Clamp(effect.Value, -24, 24);
            result[j] = new(p.Hz, p.Hz * (Math.Pow(2, adjustment / 12) - 1), wet);
        }
        return result;
    }

    // Bit 12 distinguishes an explicit set of pitch classes from legacy key IDs.
    // Reject the empty set, including when restoring malformed saved projects.
    internal static bool IsManualKey(int key) => key is > 4096 and < 8192;

    internal static bool InScale(int note, int key)
    {
        if (IsManualKey(key)) return (key & (1 << ((note % 12 + 12) % 12))) != 0;
        if (key is < 0 or > 23) return true;
        int interval = ((note - key) % 12 + 12) % 12;
        return key < 12 ? interval is 0 or 2 or 4 or 5 or 7 or 9 or 11 : interval is 0 or 2 or 3 or 5 or 7 or 8 or 10;
    }

    private static int NearestNote(double midi, int key)
    {
        int centre = (int)Math.Round(midi);
        if (InScale(centre, key)) return centre;
        // Search both ways, including across C. For equally distant notes retain
        // the legacy upward tie-break used by the built-in scales.
        int first = midi < centre ? -1 : 1;
        for (int step = 1; step <= 6; step++)
        {
            if (InScale(centre + first * step, key)) return centre + first * step;
            if (InScale(centre - first * step, key)) return centre - first * step;
        }
        return centre;
    }

    private static double DiatonicThird(double midi, int key)
    {
        int baseNote = NearestNote(midi, key);
        int next = baseNote;
        for (int steps = 0; steps < 2; steps++)
            do { next++; } while (!InScale(next, key));
        if (!IsManualKey(key)) return next - baseNote;

        // A sparse set can put the second degree two octaves away. Keep its
        // pitch class in the octave above the singer. For one allowed note
        // this yields the nearest higher occurrence, not a two-octave leap.
        while (next > Math.Round(midi) + 12) next -= 12;
        return Math.Min(12, next - midi);
    }
}
