using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundWorkshopCharacterTests
{
    private const int Rate = SoundWorkshopAudio.Rate;
    private static readonly string[] Ids = ["radio", "vinyl", "tape", "amp", "rasp"];

    [TestMethod]
    public void CharacterBypassesAtZeroAndLeavesGapsSilent()
    {
        var dry = Voice(Rate, Rate);
        Array.Clear(dry, Rate, Rate);
        foreach (var id in Ids)
        {
            CollectionAssert.AreEqual(dry, Process(dry, id, 0), id);
            var wet = Process(dry, id, 100);
            Assert.IsTrue(Difference(dry, wet) > .005, id);
            Assert.IsTrue(wet.TakeLast(Rate / 2).All(x => x == 0), id);
            Assert.IsTrue(Process(new float[20000], id, 100).All(x => x == 0), id);
            CollectionAssert.AreEqual(wet, Process(dry, id, 100), id);
        }
    }

    [TestMethod]
    public void ToneAndTimeVariationSurviveSeekingAtArbitraryFrame()
    {
        var dry = Voice(Rate, 2 * Rate);
        const int seek = 17339, from = 39103, to = 54307;
        foreach (var id in Ids)
        {
            var effect = new SoundEffect(id, 79);
            var plan = new SoundPlan([effect], []);
            var full = SoundRenderer.Render(dry, plan, 0, dry.Length / 2, default).Samples;
            var excerpt = SoundRenderer.Render(dry, plan, from, to, default).Samples;
            var shifted = dry[(seek * 2)..];
            SoundDsp.Apply(shifted, Rate, effect, default, seek);
            for (int i = 0; i < excerpt.Length; i++)
            {
                Assert.AreEqual(full[2 * from + i], excerpt[i], 2e-6f, id);
                Assert.AreEqual(full[2 * from + i], shifted[2 * (from - seek) + i], 2e-6f, id);
            }
        }
    }

    [TestMethod]
    public void RaspFollowsSustainedPitchAndDoesNotSaturateHiss()
    {
        var vowel = Voice(Rate, Rate / 2);
        var quiet = Process(vowel, "rasp", 25);
        var strong = Process(vowel, "rasp", 100);
        Assert.IsTrue(Difference(vowel, quiet) > .001);
        Assert.IsTrue(Difference(vowel, strong) > 2 * Difference(vowel, quiet));
        Assert.IsTrue(Difference(strong, Process(vowel, "drive", 100)) > .03);
        var hiss = new float[Rate];
        var random = new Random(11);
        for (int i = 0; i < hiss.Length; i += 2)
            hiss[i] = hiss[i + 1] = (random.NextSingle() - .5f) * .35f;
        CollectionAssert.AreEqual(hiss, Process(hiss, "rasp", 100));
        // 7500 Hz aliases to 150 Hz on the 44.1 kHz pitch track.
        for (int i = 0; i < hiss.Length; i += 2)
            hiss[i] = hiss[i + 1] = (float)(.25 * Math.Sin(Math.PI * 7500 * i / Rate));
        Assert.IsTrue(Difference(hiss, Process(hiss, "rasp", 100)) < .0001);
    }

    [TestMethod]
    public void CharacterModesAreDistinctBoundedAndConfinedToTheSelection()
    {
        var dry = Voice(Rate, Rate);
        const int first = 4100, last = 37200;
        var variants = new List<float[]>();
        foreach (var id in Ids)
        {
            var plan = SoundPlan.Empty.Set([new(id, 100)], (first, last), false);
            var audio = SoundRenderer.Render(dry, plan, 0, Rate, default).Samples;
            CollectionAssert.AreEqual(dry[..(2 * first + 2)], audio[..(2 * first + 2)], id);
            CollectionAssert.AreEqual(dry[(2 * last - 2)..], audio[(2 * last - 2)..], id);
            foreach (var previous in variants) Assert.IsTrue(Difference(audio, previous) > .015, id);
            variants.Add(audio);
            foreach (int rate in new[] { 8000, 44100, 48000, 384000 })
            {
                var hot = Voice(rate, rate / 6);
                for (int i = 0; i < hot.Length; i++) hot[i] = Math.Clamp(hot[i] * 5, -1, 1);
                SoundDsp.Apply(hot, rate, new(id, 100), default, 10231);
                Assert.IsTrue(hot.All(x => float.IsFinite(x) && Math.Abs(x) <= 1), id);
            }
        }
    }

    private static float[] Voice(int rate, int frames)
    {
        var voice = new float[frames * 2];
        for (int i = 0; i < frames; i++)
        {
            double t = i / (double)rate, x = Math.Tau * 215 * t + .7 * Math.Sin(Math.Tau * 4.7 * t);
            float value = (float)(.21 * Math.Sin(x) + .11 * Math.Sin(3 * x) + .06 * Math.Sin(5 * x));
            voice[i * 2] = value;
            voice[i * 2 + 1] = value * .83f;
        }
        return voice;
    }

    private static float[] Process(float[] dry, string id, double value)
    {
        var copy = (float[])dry.Clone();
        SoundDsp.Apply(copy, Rate, new(id, value), default);
        return copy;
    }

    private static double Difference(float[] a, float[] b)
    {
        double sum = 0;
        for (int i = 0; i < a.Length; i++) sum += (a[i] - b[i]) * (a[i] - b[i]);
        return Math.Sqrt(sum / a.Length);
    }
}
