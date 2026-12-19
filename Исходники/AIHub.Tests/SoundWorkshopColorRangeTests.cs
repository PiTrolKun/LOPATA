using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundWorkshopColorRangeTests
{
    private const int Rate = SoundWorkshopAudio.Rate;
    private static readonly (string Id, int Direction)[] Cases =
    [
        ("amp", 1), ("drive", 1), ("radio", 1), ("vinyl", 1), ("tape", 1),
        ("rasp", 1), ("robot", 1), ("brightness", 1), ("brightness", -1),
        ("formant", 1), ("formant", -1)
    ];

    [TestMethod]
    public void ColorExtendsContinuouslyPastBothEdgesAndChangesThroughoutTheRange()
    {
        var dry = Voice(Rate, Rate / 2);
        foreach (var (id, direction) in Cases)
        {
            float[] Render(double value)
            {
                var wet = (float[])dry.Clone();
                SoundDsp.Apply(wet, Rate, new(id, direction * value), default);
                return wet;
            }

            var edge = Render(100);
            var step = Render(100.001);
            var half = Render(150);
            var full = Render(200);
            var label = $"{id} {direction * 200}";
            double level = Rms(edge);
            double firstStep = Rms(edge, step);
            Assert.IsTrue(firstStep > 0 && firstStep < .002 * level, label);
            Assert.IsTrue(Rms(edge, half) > .02 * level, label);
            Assert.IsTrue(Rms(half, full) > .02 * level, label);
            Assert.IsTrue(Rms(full) < 1.5 * level, label);
        }
    }

    [TestMethod]
    public void FuzzCreatesStrongOddHarmonicsEvenOnQuietNotesWithoutLevelSurges()
    {
        foreach (string id in new[] { "drive", "amp" })
        foreach (float amplitude in new[] { .003f, .32f })
        {
            var edge = new float[Rate * 2];
            for (int i = 0; i < Rate; i++)
                edge[2 * i] = amplitude * (float)Math.Sin(Math.Tau * 200 * i / Rate);
            var fuzz = (float[])edge.Clone();
            SoundDsp.Apply(edge, Rate, new(id, 100), default);
            SoundDsp.Apply(fuzz, Rate, new(id, 200), default);
            double fundamental = Harmonic(fuzz, 200);
            double third = Harmonic(fuzz, 600);
            Assert.IsTrue(third > .23 * fundamental, id);
            if (amplitude < .01f) Assert.IsTrue(third > 20 * Harmonic(edge, 600), id);
            Assert.IsTrue(Rms(fuzz) < Rms(edge) * 1.35, id);
            Assert.IsTrue(fuzz.Where((_, i) => (i & 1) != 0).All(x => x == 0), id);
        }

        static double Harmonic(float[] data, int frequency)
        {
            double real = 0, imaginary = 0;
            for (int frame = Rate / 2; frame < Rate; frame++)
            {
                double phase = Math.Tau * frequency * frame / Rate;
                real += data[frame * 2] * Math.Cos(phase);
                imaginary += data[frame * 2] * Math.Sin(phase);
            }
            return Math.Sqrt(real * real + imaginary * imaginary);
        }
    }

    [TestMethod]
    public void ExtremeColorRemainsStableOnLoudInputAndLeavesSilenceQuiet()
    {
        foreach (int rate in new[] { 8000, 48000, 384000 })
        {
            var dry = Voice(rate, rate / 6);
            for (int i = 0; i < dry.Length; i++) dry[i] = Math.Clamp(dry[i] * 8, -1, 1);
            foreach (var (id, direction) in Cases)
            {
                var wet = (float[])dry.Clone();
                var effect = new SoundEffect(id, direction * 200);
                SoundDsp.Apply(wet, rate, effect, default, 20579);
                // Brightness, spectral shaping and ring modulation use the float mixer's headroom.
                double bound = id switch { "brightness" or "formant" => 4, "robot" => 1.36, _ => 1 };
                Assert.IsTrue(wet.All(x => float.IsFinite(x) && Math.Abs(x) <= bound), $"{id} {rate}");
                Array.Clear(wet);
                SoundDsp.Apply(wet, rate, effect, default, 20579);
                Assert.IsTrue(wet.All(x => x == 0), $"{id} {rate}");
            }
        }
    }

    [TestMethod]
    public void ExtremeColorPreviewMatchesTheSamePartOfTheFullRender()
    {
        var dry = Voice(Rate, Rate * 2);
        const int from = 37521, to = 53389;
        foreach (var (id, direction) in Cases)
        {
            var plan = new SoundPlan([new(id, direction * 200)], []);
            var full = SoundRenderer.Render(dry, plan, 0, dry.Length / 2, default).Samples;
            var clip = SoundRenderer.Render(dry, plan, from, to, default).Samples;
            for (int i = 0; i < clip.Length; i++)
                Assert.AreEqual(full[2 * from + i], clip[i], 2e-6f, id);
        }
    }

    private static float[] Voice(int rate, int frames)
    {
        var data = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double x = Math.Tau * 180 * i / rate;
            float value = (float)(.21 * Math.Sin(x) + .13 * Math.Sin(3 * x)
                + .06 * Math.Sin(6 * x) + .04 * Math.Sin(14 * x));
            data[i * 2] = value;
            data[i * 2 + 1] = value * .8f;
        }
        return data;
    }

    private static double Rms(float[] a, float[]? b = null)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++)
        {
            double x = a[i] - (b?[i] ?? 0);
            sum += x * x;
        }
        return Math.Sqrt(sum / a.Length);
    }
}
