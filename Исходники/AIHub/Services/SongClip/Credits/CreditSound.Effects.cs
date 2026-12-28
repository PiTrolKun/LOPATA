using System.IO;
using static System.Math;

namespace AIHub.Services.SongClip.Credits;

internal sealed partial class CreditSound
{
    const int S = 48000;
    const double P = 2 * PI;
    static int N(double t) => (int)Round(S * t);
    readonly double[][] b;
    readonly Random rng;
    readonly int count;
    private CreditSound(int frames, Random random)
    {
        count = 2000 * frames; b = [new double[count], new double[count]]; rng = random;
    }
    double Frac() => rng.NextDouble();
    double U(double a, double z) => a + (z - a) * Frac();
    double Bipolar() => Frac() * 2 - 1;
    static double Sat(double t) => Clamp(t, 0, 1);
    static double Smooth(double t) { t = Sat(t); return t * t * (3 - 2 * t); }
    static double Coef(double h) => 1 - Exp(-P * h / S);
    void Pan(int j, double v, double x)
    {
        if (j >= count || j < 0) return;
        x = Clamp(x, -1, 1);
        b[0][j] += v * Sqrt(.5 - .5 * x);
        b[1][j] += v * Sqrt(.5 + .5 * x);
    }
    // A very small spring and a short series of electrical micro-arcs.
    void Strike(double time, double amount, double position)
    {
        int start = N(time);
        double h = U(.93, 1.08), lp = 0, bass = 0;
        for (int i = 0; i < N(.16); i++)
        {
            double t = i / (double)S;
            lp += .69 * (Bipolar() - lp); bass += .165 * (lp - bass);
            double impulse = (lp - bass) * Exp(-t * 355) * .59
                + .155 * Sin(P * h * (1320 * t + 1.12 * (1 - Exp(-t * 450)))) * Exp(-t * 280)
                + .133 * Sin(P * h * 617 * t) * Exp(-t * 179)
                + .10 * Sin(P * h * 2361 * t) * Exp(-t * 136)
                + .051 * Sin(P * h * 392 * t) * Exp(-t * 93)
                + .021 * Sin(P * h * 3268 * t) * Exp(-t * 72);
            Pan(start + i, amount * impulse * Smooth(t * 8000), position);
        }
        for (int k = 0; k < 19; k++)
        {
            double at = U(.001, .102), a = U(.13, .5) * amount * Exp(-at * 24);
            int j = start + N(at);
            double l = 0, m = 0;
            for (int i = 0; i < N(.017); i++)
            {
                l += .55 * (Bipolar() - l); m += .15 * (l - m);
                Pan(i + j, (l - m) * Exp(-i / U(27, 56)) * a, position);
            }
        }
    }
    void Neon()
    {
        var on = new (double start, double stop, double power)[]{
            (.002,.321,.75),(.628,1.07,.88),(1.447,4,1)
        };
        foreach (var v in on)
        {
            var pos = U(-.13, .13);
            var (open, close, power) = v;
            if (open > .1) Strike(open - .036, .21, pos);
            Strike(open, .58 * power, pos);
            Strike(open + U(.012, .024), .34 * power, pos + .07);
            if (close < 3.99) Strike(close - .004, .20, pos - .08);
            int j = N(open), length = N(close - open);
            double low = 0, high = 0, body = 0;
            for (int i = 0; i < length; i++)
            {
                double t = i / (double)S, q = (j + i) / (double)S;
                double atk = Exp(-19 * t);
                double env = Smooth(t / .002) * Smooth((length - i) / (S * (close < 3.99 ? .008 : .14)));
                double f = P * 50 * q + .022 * Sin(7 * q);
                double core = Sin(2 * f + .1) + .46 * Sin(4 * f + .47) + .18 * Sin(6 * f + 1.92) + .14 * Sin(8 * f) + .09 * Sin(14 * f);
                double ac = Pow(Abs(Sin(f)), 18);
                high += .43 * (Bipolar() - high); low += .139 * (high - low); body += .032 * (low - body);
                double rasp = (high - low) * (.18 + .82 * ac) + (low - body) * .24;
                double arc = (high - low) * (.5 + .5 * Sin(t * P * 100)) * (.28 * Exp(-29 * t));
                double torch = .019 * core * (1 + .1 * Sin(q * 21) + 1.85 * atk) + (.045 + .10 * atk) * rasp + arc;
                torch += .039 * Sin(P * (142 * t + 1.6 * (1 - Exp(-t * 70)))) * Exp(-t * 42);
                Pan(j + i, power * env * torch, pos);
            }
        }
    }
    void Space(double blend)
    {
        // Short diffuse reflections; keep pauses quiet.
        int[] taps = { N(.0173), N(.0238), N(.0307), N(.0471), N(.0665), N(.0797), N(.0837), N(.0991) };
        double[] lines = new double[taps.Length], sm = new double[taps.Length];
        double[][] delays = taps.Select(n => new double[n]).ToArray();
        var feedback = taps.Select(t => Pow(.001, (double)t / S / .52)).ToArray();
        for (int i = 0; i < count; i++)
        {
            double sum = 0;
            for (int k = 0; k < 8; k++)
            {
                var a = delays[k][i % taps[k]];
                sm[k] += .49 * (a - sm[k]); lines[k] = sm[k]; sum += sm[k];
            }
            for (int k = 0; k < 8; k++)
            {
                delays[k][i % taps[k]] = (k % 3 == 0 ? -1 : 1) * b[k % 2][i] + (sum * .25 - lines[k]) * feedback[k];
            }
            b[0][i] += blend * (lines[0] + lines[2] - lines[1] + lines[5]);
            b[1][i] += blend * (lines[3] + lines[4] + lines[6] - lines[7]);
        }
    }

    // Inharmonic specks keep the rain unpitched. No scale or melodic sequence.
    void Grain(double at, double freq, double decay, double amount, double pan)
    {
        int j = N(at), length = N(decay * 5.7);
        double speed = P * freq / S, chirp = U(.008, .045), bent = 0;
        double noise = 0, baseNoise = 0;
        double c1 = U(1.43, 1.81), c2 = U(2.03, 2.4);
        for (int i = 0; i < length; i++)
        {
            double t = i / (double)S, u = t / decay, env = Exp(-u);
            bent += speed * (1 - chirp * Min(1, u * .56));
            noise += .55 * (Bipolar() - noise); baseNoise += .20 * (noise - baseNoise);
            double glass = Sin(bent) + .39 * Sin(c1 * bent) + .17 * Sin(c2 * bent);
            double dsp = (.52 * glass + (noise - baseNoise) * 2.1 * Exp(-u * 2)) * amount * env * Smooth(t / .0014);
            Pan(i + j, dsp, pan);
        }
    }
    void Rain(double start, double duration, int num)
    {
        double density = Min(1, Sqrt(num / 60d));
        // A stream is audible as a single texture with a few bright tips.
        var groups = (int)(duration * (36 + 11 * density));
        for (int k = 0; k < groups; k++)
        {
            double pos = U(-.84, .84), u = U(.012, .93);
            double fr = U(1800, 4440) * (1.05 - .49 * u);
            double level = U(.013, .036) * Pow(Sin(PI * u), .6);
            int steps = (int)U(2, 7);
            double dt = U(.006, .026);
            for (int i = 0; i < steps; i++)
            {
                double when = u * duration + i * dt;
                if (when >= duration - .02) break;
                Grain(start + when, fr * Pow(U(.95, 1.015), i), U(.009, .027),
                    level * U(.45, 1.1), pos);
            }
        }
        // Low haze behind the descending grains, receding as their last gaps close.
        for (int channel = 0; channel < 3; channel++)
        {
            double l = 0, h = 0;
            for (int i = 0; i < N(duration); i++)
            {
                double t = i / (duration * S), v = Smooth(t / .45) * Smooth((1 - t) / .55);
                double cutoff = (4200 - 3200 * t) * (1 + .115 * Sin((t * 4 + .26 * channel) * P));
                l += Coef(cutoff) * (Bipolar() - l); h += Coef(.45 * cutoff) * (l - h);
                Pan(N(start) + i, (l - h) * v * .037, channel - .99);
            }
        }
        // Subtle impact of pixel clusters settling into the type.
        for (int i = 0; i < 33; i++)
        {
            double a = U(.54, .986);
            Grain(start + a * duration, U(910, 2510), U(.009, .028), U(.010, .032), U(-.68, .68));
        }
        // Last few points land, then leave room for reading.
        double close = start + duration;
        Grain(close - .058, U(1510, 1750), .023, .029, .18);
        Grain(close - .019, U(1240, 1430), .032, .029, -.12);
        Grain(close, U(780, 870), .027, .023, 0);
        Grain(close, U(2780, 2950), .079, .024, .24);
    }
    void Slide(double at, double duration)
    {
        // Air displaced by the falling group. Maximum speed is near the lower edge.
        var length = N(duration + .12);
        for (int ch = 0; ch < 3; ch++)
        {
            double a = 0, b = 0, c = 0, d = 0;
            double m = U(.89, 1.16);
            for (int i = 0; i < length; i++)
            {
                double t = i / (duration * S), q = Smooth((t - .18) / .77);
                double sky = Smooth(t / .68) * Smooth((1.02 - t) / .45);
                double low = Smooth((t - .13) / .61) * Smooth((1.09 - t) / .35);
                double f = Coef(m * (1670 * Pow(1 - q, 1.96) + 112));
                double g = Coef(m * (311 * (1 - q) + 78));
                double u = Bipolar();
                a += f * (u - a); b += f * .4 * (a - b); c += g * (u - c); d += g * .35 * (c - d);
                var swish = (a - b) * (.044 + .058 * q) * sky + (c - d) * (.085 + .130 * q) * low;
                Pan(N(at) + i, swish, (ch - 1) * (.87 - .4 * q));
            }
        }
        // A low, short, centre-weighted pressure pulse under the airy pass.
        for (int i = 0; i < length; i++)
        {
            double t = i / (duration * S), v = Smooth((t - .45) / .31) * Smooth((1.06 - t) / .29);
            Pan(N(at) + i, .030 * v * Sin(P * duration * (166 * t - 72 * t * t)), 0);
        }
    }
}
