namespace AIHub.Services;

internal static partial class SoundDsp
{
    private static void Character(float[] stereo, int sampleRate, string id, float amount, int startFrame,
        CancellationToken token)
    {
        if (amount <= 0) return;
        if (id == "rasp")
        {
            Rasp(stereo, sampleRate, amount, startFrame, token);
            return;
        }

        bool radio = id == "radio", amp = id == "amp", vinyl = id == "vinyl";
        float mix = Math.Min(1, amount), extra = Math.Max(0, amount - 1);
        var left = new CharacterChannel(sampleRate, id, extra);
        var right = new CharacterChannel(sampleRate, id, extra);
        var head = vinyl || id == "tape" ? new MovingHead(stereo, sampleRate) : null;
        float envelope = 0, hiss = 0;
        float rise = Response(sampleRate, .0015), fall = Response(sampleRate, .009);
        float noiseTone = Response(sampleRate, 1 / (Math.Tau * (radio ? 2400 : vinyl ? 4200 : 7800)));
        for (int i = 0; i < stereo.Length; i += 2)
        {
            if ((i & 16383) == 0) token.ThrowIfCancellationRequested();
            long frame = (long)startFrame + i / 2;
            float l = stereo[i], r = stereo[i + 1], noise = 0;
            if (head != null)
            {
                // Disc eccentricity follows 33 1/3 rpm. Tape has slower drift plus faster capstan flutter.
                double phase = frame * Math.Tau / sampleRate;
                double drift = vinyl
                    ? .00064 * Math.Sin(phase * (5.0 / 9)) + .00008 * Math.Sin(phase * 2.22)
                    : .00083 * Math.Sin(phase * .86) + .000096 * Math.Sin(phase * 6.34) + .000026 * Math.Sin(phase * 14.9);
                // Modulate the sampling position by depth, not the mix of two delayed copies.
                double offset = drift * amount;
                if (extra > 0)
                {
                    // A warped disc wobbles slowly. Worn tape slips more abruptly.
                    double time = frame / (double)sampleRate;
                    offset += extra * (vinyl ? .0035 * Roughness(time * 2.3)
                        : .0025 * Roughness(time * 4.7) + .00022 * Math.Sin(phase * 17.3));
                }
                (l, r) = head.Read(i / 2, offset * sampleRate);
                if (!vinyl && extra > 0)
                {
                    float dropout = SmoothStep((Roughness(frame * 9.5 / sampleRate + 47) - .43) * 2.35);
                    float contact = 1 - .86f * extra * dropout;
                    l *= contact;
                    r *= contact;
                }
            }
            if (radio)
            {
                float mid = (l + r) * .5f;
                l = Interpolate(l, mid, .93f + .07f * extra);
                r = Interpolate(r, mid, .93f + .07f * extra);
            }
            if (!amp)
            {
                float level = Math.Max(Math.Abs(l), Math.Abs(r));
                envelope = Interpolate(envelope, level, level > envelope ? rise : fall);
                if (envelope < 1e-8f) envelope = 0;
                float white = GrainNoise(frame);
                hiss = Interpolate(hiss, white, noiseTone);
                // Noise follows the voice. There is no independent bed running in gaps.
                float texture = radio ? hiss * .022f : (white - hiss) * .018f;
                if (vinyl)
                {
                    float dust = SmoothStep((Roughness(frame * 157.0 / sampleRate) - .81) * 6);
                    texture = hiss * (.009f + dust * .072f);
                }
                noise = texture * Math.Min(.3f, envelope) * SmoothStep(envelope * 1000) * (1 + 6 * extra);
            }
            float wetL = left.Process(l, noise);
            float wetR = right.Process(r, noise);
            stereo[i] = Interpolate(head != null ? l : stereo[i], wetL, mix);
            stereo[i + 1] = Interpolate(head != null ? r : stereo[i + 1], wetR, mix);
        }
    }

    // Independent filters per channel. The amp has a bass cut before distortion and
    // a resonant loudspeaker roll-off afterwards. Tape and disc preserve more bandwidth.
    private sealed class CharacterChannel
    {
        private readonly ToneFilter _bass, _presence, _high;
        private readonly ToneFilter? _cabinet;
        private readonly HardFuzz? _fuzz;
        private readonly float _drive, _output;
        private float _previous, _denominator = 1;

        internal CharacterChannel(int rate, string id, float extra)
        {
            // Morph the hardware parameters beyond 100%. The original wet mix is already full.
            var (low, center, boost, high, drive, output) = id switch
            {
                "radio" => (Morph(335, 590), 1550f, Morph(4, 6.5f), Morph(3170, 1980), Morph(3.8f, 7.2f), Morph(.34f, .23f)),
                "vinyl" => (43f, 230f, Morph(1.8f, 3), Morph(10800, 4700), Morph(1.55f, 2.8f), Morph(.7f, .41f)),
                "tape" => (Morph(60, 160), 140f, Morph(2.3f, 4), Morph(5900, 2560), Morph(2.7f, 4.7f), Morph(.45f, .34f)),
                "amp" => (115f, Morph(2150, 1550), Morph(4.5f, 7), Morph(4300, 3900), 9.5f, .23f),
                _ => throw new NotSupportedException(id)
            };
            _drive = drive;
            _output = output;
            _bass = new ToneFilter(rate, low, .76, highPass: true);
            _presence = new ToneFilter(rate, center, 1.05, boost);
            _high = new ToneFilter(rate, high, .76);
            if (id == "amp")
            {
                _cabinet = new ToneFilter(rate, 5200, .68);
                if (extra > 0) _fuzz = new HardFuzz(rate, extra);
            }

            float Morph(float edge, float extreme) => Interpolate(edge, extreme, extra);
        }

        internal float Process(float dry, float noise)
        {
            float x = _presence.Transform(_bass.Transform(dry)) * _drive;
            // Average x/sqrt(1+x²) between adjacent samples using its analytic integral.
            // The rationalized form stays stable when both samples have the same value.
            float denominator = MathF.Sqrt(1 + x * x);
            float driven = (x + _previous) / (denominator + _denominator);
            if (_fuzz != null) driven = _fuzz.Mix(_previous, x, driven);
            _previous = x;
            _denominator = denominator;
            float wet = _high.Transform(driven * _output + noise);
            if (_cabinet != null) wet = _cabinet.Transform(wet);
            return Math.Abs(wet) < 1e-20f ? 0 : Math.Clamp(wet, -.99f, .99f);
        }
    }

    // Trapezoidal state-variable filter. Keep integrators in double precision:
    // at 43 Hz, rounding float feedback can make a seek differ from a full pass.
    private sealed class ToneFilter
    {
        private readonly double _a, _b, _c, _direct, _band, _low;
        private double _s1, _s2;

        internal ToneFilter(int rate, double hz, double q, double boost = 0, bool highPass = false)
        {
            double g = Math.Tan(Math.PI * Math.Min(.42, hz / (double)rate));
            _a = 1 / (1 + g * (g + 1 / q));
            _b = g * _a;
            _c = g * _b;
            _direct = highPass || boost != 0 ? 1 : 0;
            _band = (highPass ? -1 : Math.Pow(10, boost / 20) - 1) / q;
            _low = highPass ? -1 : boost == 0 ? 1 : 0;
        }

        internal float Transform(float sample)
        {
            double d = sample - _s2;
            double band = _a * _s1 + _b * d;
            double low = _s2 + _b * _s1 + _c * d;
            _s1 = 2 * band - _s1;
            _s2 = 2 * low - _s2;
            if (Math.Abs(_s1) + Math.Abs(_s2) < 1e-24) _s1 = _s2 = 0;
            return (float)(_direct * sample + _band * band + _low * low);
        }
    }

    // Aperiodic modulation of voiced cycles. Avoid exciting consonants and breaths.
    // Confidence is interpolated on the same global analysis lattice after seeking.
    private static void Rasp(float[] data, int rate, float amount, int startFrame, CancellationToken token)
    {
        int frames = data.Length / 2;
        if (frames < rate / 20) return;
        int hop = (rate == 44100 ? 6 : Math.Max(1, (int)Math.Round(rate / 6400.0))) * 64;
        int lead = (startFrame % hop + hop) % hop;
        var analysis = data;
        if (lead != 0)
        {
            // The 44.1 kHz renderer aligns padded windows to 3072 frames, so it never needs this copy.
            analysis = new float[data.Length + 2 * lead];
            data.CopyTo(analysis, 2 * lead);
        }
        var pitch = TrackPitch(analysis, rate, hop, token);
        var head = new MovingHead(data, rate);
        float extra = Math.Max(0, amount - 1);
        float low = 0, power = 0, lowPower = 0;
        float cutoff = Response(rate, 1 / (Math.Tau * 1500));
        float follow = Response(rate, .004);
        for (int frame = 0; frame < frames; frame++)
        {
            if ((frame & 8191) == 0) token.ThrowIfCancellationRequested();
            // A high whistle can alias into the analysis range of the decimated pitch detector.
            // Check the un-decimated signal too, and leave predominantly hiss-like sounds alone.
            float mono = (data[frame * 2] + data[frame * 2 + 1]) * .5f;
            low = Interpolate(low, mono, cutoff);
            power = Interpolate(power, mono * mono, follow);
            lowPower = Interpolate(lowPower, low * low, follow);
            if (power < 1e-20f) power = lowPower = low = 0;
            float vowel = SmoothStep((lowPower / (power + 1e-7f) - .25) / .32);
            int point = (frame + lead) / hop;
            float t = SmoothStep((frame + lead) % hop / (double)hop);
            float strength = amount * vowel * Interpolate(Voiced(point), Voiced(point + 1), t);
            float period = Interpolate(Period(point), Period(point + 1), t);
            double time = ((long)startFrame + frame) / (double)rate;
            float strain = Roughness(time * 117);
            float jitter = Roughness(time * 193 + 17);
            double rough = .021 * jitter + .012 * strain;
            if (extra > 0) rough += extra * (.024 * jitter + .018 * Roughness(time * 283));
            var (l, r) = head.Read(frame, strength * period * rough);
            if (strength == 0) continue;
            float change = strength * (.32f * strain + .14f * jitter - .035f);
            data[2 * frame] = Perturb(l, change);
            data[2 * frame + 1] = Perturb(r, change);
        }

        float Voiced(int index) => index > 0 && index + 1 < pitch.Length
            ? (float)Math.Min(pitch[index].Confidence, Math.Min(pitch[index - 1].Confidence, pitch[index + 1].Confidence)) : 0;
        float Period(int index) => (float)(rate / Math.Max(96, pitch[index].Hz));
        static float Perturb(float sample, float change)
        {
            float delta = sample * change;
            float room = Math.Max(0, 1 - Math.Abs(sample));
            return sample + (change <= 0 ? delta : delta * room / (room + Math.Abs(delta) + 1e-8f));
        }
    }

    // A short stereo ring preserves the unprocessed samples behind the moving read point.
    // Future samples are still dry. Taper movement at file ends to retain the first and last frame.
    private sealed class MovingHead(float[] data, int rate)
    {
        // Even at 200%, the disc moves by at most 4.94 ms, tape by 4.63 ms.
        private readonly float[] _past = new float[(rate / 200 + 4) * 2];
        internal (float L, float R) Read(int frame, double offset)
        {
            int i = 2 * frame, slot = i % _past.Length;
            _past[slot] = data[i];
            _past[slot + 1] = data[i + 1];
            int last = data.Length / 2 - 1;
            offset *= SmoothStep(Math.Min(frame, last - frame) * 150.0 / rate);
            int whole = (int)Math.Floor(offset);
            int a = 2 * Math.Clamp(frame + whole, 0, last), b = Math.Min(2 * last, a + 2);
            float t = (float)(offset - whole);
            return (Interpolate(Dry(a), Dry(b), t), Interpolate(Dry(a + 1), Dry(b + 1), t));
            float Dry(int j) => j < i ? _past[j % _past.Length] : data[j];
        }
    }

    private static float Roughness(double position)
    {
        long from = (long)Math.Floor(position);
        return Interpolate(GrainNoise(from), GrainNoise(from + 1), SmoothStep(position - from));
    }

    private static float GrainNoise(long index)
    {
        // A sample-addressed integer mixer keeps modulation independent of buffer boundaries.
        uint x = unchecked((uint)index + 0x9E3779B9u);
        x = unchecked((x ^ (x >> 16)) * 0x7FEB352Du);
        x = unchecked((x ^ (x >> 15)) * 0x846CA68Bu);
        return (int)(x ^ (x >> 16)) * (1f / 2147483648f);
    }
}
