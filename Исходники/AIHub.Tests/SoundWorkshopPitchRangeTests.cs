using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundWorkshopPitchRangeTests
{
    const int Rate = 44100;

    [TestMethod]
    public void PitchReachesTwoOctavesAndPreservesThousandthsOfASemitone()
    {
        foreach (int rate in new[] { Rate, 48000 })
        {
            foreach (double hz in new[] { 220d, 440d, 788d })
                foreach (double value in new[] { -24d, -23.999, 23.999, 24d })
                    CheckShift(rate, hz, value);
            foreach (double value in new[] { -1.005, -.001, .001, 1.004, 1.005, 1.006 })
                CheckShift(rate, 220, value);
        }

        static void CheckShift(int rate, double hz, double expected)
        {
            var samples = Tone(rate, _ => hz);
            SoundDsp.Apply(samples, rate, new("pitch", expected), default);
            double[] times = Crossings(samples, rate);
            double actual = (times.Length - 1) / (times[^1] - times[0]);
            Assert.AreEqual(expected, 12 * Math.Log2(actual / hz), .0004, $"{hz} Hz, {rate} Hz");
        }
    }

    [TestMethod]
    public void VibratoContinuesToIncreaseInBothDepthAndSpeed()
    {
        static (double Span, double Cycles) Measure(double strength, double speed)
        {
            var voice = Tone(Rate, _ => 220);
            SoundDsp.Apply(voice, Rate, new("vibrato", strength, speed), default);
            var frequencies = InstantaneousHz(voice);
            int cycles = 0;
            bool below = false;
            foreach (double hz in frequencies)
            {
                if (hz < 217) below = true;
                if (below && hz > 223)
                {
                    below = false;
                    cycles++;
                }
            }
            return (SpanHz(frequencies), cycles / 1.5);
        }

        var normal = Measure(100, 100);
        var deep = Measure(200, 100);
        var fast = Measure(200, 200);
        Assert.AreEqual(2, deep.Span / normal.Span, .1);
        Assert.AreEqual(7.5, normal.Cycles, .7);
        Assert.AreEqual(11.5, fast.Cycles, .7);
    }

    [TestMethod]
    public void HarmonyBoostsTheSecondVoiceWithoutLosingTheOriginal()
    {
        foreach (double strength in new[] { 100d, 150d, 200d })
        {
            var voice = Tone(Rate, _ => 220);
            SoundDsp.Apply(voice, Rate, new("harmony", strength), default);
            double original = Amplitude(voice, 220);
            double harmony = Amplitude(voice, 220 * Math.Pow(2, 7.0 / 12));
            Assert.IsTrue(original > .2);
            Assert.AreEqual(.007 * strength, harmony / original, .015);
        }
    }

    [TestMethod]
    public void HardTuningHoldsANoteAcrossSmallBoundaryExcursionsAndFollowsTheNextNote()
    {
        var dry = Tone(Rate, t => 220 * Math.Pow(2, .58 * Math.Sin(Math.Tau * 5 * t) / 12));
        var regular = (float[])dry.Clone();
        var medium = (float[])dry.Clone();
        var hard = (float[])dry.Clone();
        SoundDsp.Apply(regular, Rate, new("tune", 100, 100), default);
        SoundDsp.Apply(medium, Rate, new("tune", 150, 100), default);
        SoundDsp.Apply(hard, Rate, new("tune", 200, 100), default);
        double initial = SpanHz(InstantaneousHz(regular));
        double middle = SpanHz(InstantaneousHz(medium));
        double held = SpanHz(InstantaneousHz(hard));
        Assert.IsTrue(initial > 18 && middle < initial && middle > held && held < 4,
            $"Frequency spans {initial}, {middle}, {held} Hz");

        var change = Tone(Rate, t => t < 1 ? 223 : 230);
        SoundDsp.Apply(change, Rate, new("tune", 200, 100), default);
        double[] hz = InstantaneousHz(change);
        Assert.AreEqual(220, hz.Take(100).Average(), .2);
        Assert.AreEqual(233.082, hz.TakeLast(100).Average(), .2);
    }

    [TestMethod]
    public void ExtremeSettingsAreFiniteOnShortBuffersAndLeaveTheEndsIntact()
    {
        SoundEffect[] effects = [new("pitch", -24), new("pitch", 24), new("vibrato", 200, 200),
            new("harmony", 200), new("tune", 200, 100, 4097)];
        foreach (int rate in new[] { 8000, Rate, 96000 })
        {
            var source = Tone(rate, _ => 110);
            foreach (int length in new[] { 1, rate / 32, rate / 22, rate / 21, rate / 8 + 1 })
                foreach (var effect in effects)
                {
                    var voice = source[..(2 * length)];
                    SoundDsp.Apply(voice, rate, effect, default);
                    Assert.IsTrue(voice.All(x => float.IsFinite(x) && Math.Abs(x) < 1), effect.Id);
                    Assert.AreEqual(source[0], voice[0]);
                    Assert.AreEqual(source[2 * length - 1], voice[^1]);
                }
        }
    }

    static float[] Tone(int rate, Func<double, double> frequency)
    {
        var samples = new float[4 * rate];
        double phase = .31;
        for (int i = 0; i < samples.Length / 2; i++)
        {
            samples[2 * i] = samples[2 * i + 1] = (float)(.42 * Math.Sin(phase));
            phase += Math.Tau * frequency(i / (double)rate) / rate;
        }
        return samples;
    }

    // Measure rendered samples independently of the tuner's pitch estimator.
    static double[] Crossings(float[] samples, int rate)
    {
        var times = new List<double>();
        for (int i = rate / 4; i < samples.Length / 2 - rate / 4; i++)
        {
            double a = samples[2 * i - 2], b = samples[2 * i];
            if (a <= 0 && b > 0) times.Add((i - b / (b - a)) / rate);
        }
        return times.ToArray();
    }

    static double[] InstantaneousHz(float[] samples)
    {
        var times = Crossings(samples, Rate);
        return times.Zip(times.Skip(1), (a, b) => 1 / (b - a)).ToArray();
    }

    static double SpanHz(double[] frequencies)
    {
        Array.Sort(frequencies);
        int trim = frequencies.Length / 50;
        return frequencies[frequencies.Length - trim - 1] - frequencies[trim];
    }

    static double Amplitude(float[] samples, double hz)
    {
        double a = 0, b = 0;
        for (int i = Rate / 2; i < Rate * 3 / 2; i++)
        {
            double angle = Math.Tau * i * hz / Rate;
            a += samples[2 * i] * Math.Sin(angle);
            b += samples[2 * i] * Math.Cos(angle);
        }
        return 2 * Math.Sqrt(a * a + b * b) / Rate;
    }
}
