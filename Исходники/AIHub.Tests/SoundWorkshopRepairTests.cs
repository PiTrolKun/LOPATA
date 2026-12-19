using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundWorkshopRepairTests
{
    private static double Tone(int hz, int frame, int rate) => Math.Sin(Math.Tau * hz * frame / rate);

    // Measure the actual requested tone, rather than treating a quieter track as a successful repair.
    private static double Amplitude(float[] samples, int channel, int hz, int rate)
    {
        double x = 0, y = 0;
        for (int i = rate / 2; i < rate + rate / 2; i++) {
            double phase = Math.Tau * hz * i / rate;
            x += samples[2 * i + channel] * Math.Sin(phase);
            y += samples[2 * i + channel] * Math.Cos(phase);
        }
        return 2 * Math.Sqrt(x * x + y * y) / rate;
    }

    [TestMethod]
    public void MainsRemovalAttenuatesTheSelectedHarmonicsAndRetainsAdjacentFrequencies()
    {
        foreach (int rate in new[] { 8000, 44100, 48000, 96000 })
        foreach (int hz in new[] { 50, 60 }) {
            var data = new float[rate * 4];
            for (int i = 0; i < rate * 2; i++) {
                for (int h = 1; h <= 4; h++) data[2 * i] += (float)(.1 * Tone(h * hz, i, rate));
                data[2 * i] += (float)(.3 * Tone(323, i, rate));
                data[2 * i + 1] = (float)(.2 * Tone(110 - hz, i, rate));
            }
            var half = data.ToArray();
            SoundDsp.Apply(half, rate, new("hum", 50, MainsHz: hz), default);
            SoundDsp.Apply(data, rate, new("hum", 100, MainsHz: hz), default);
            for (int h = 1; h <= 4; h++) {
                Assert.IsTrue(Amplitude(data, 0, hz * h, rate) < .001);
                Assert.AreEqual(.05, Amplitude(half, 0, hz * h, rate), .002);
            }
            Assert.AreEqual(.3, Amplitude(data, 0, 323, rate), .002);
            Assert.AreEqual(.2, Amplitude(data, 1, 110 - hz, rate), .012);
        }
    }

    [TestMethod]
    public void LowCutRemovesOffsetAndRumbleWithoutRemovingTheLowVoice()
    {
        const int rate = 48000;
        var data = new float[rate * 4];
        for (int i = 0; i < rate * 2; i++) {
            data[i * 2] = (float)(.2 + .3 * Tone(6, i, rate) + .4 * Tone(110, i, rate));
            data[i * 2 + 1] = -.28f;
        }
        SoundDsp.Apply(data, rate, new("lowcut", 100), default);
        Assert.IsTrue(Amplitude(data, 0, 0, rate) < .00001);
        Assert.IsTrue(Amplitude(data, 0, 6, rate) < .02);
        Assert.IsTrue(Amplitude(data, 0, 110, rate) > .365);
        Assert.IsTrue(data.Where((_, i) => i % 2 == 1).All(x => Math.Abs(x) < .00001));
    }

    [TestMethod]
    public void PeakLimiterLooksAcrossBlockEdgesAndPreservesStereoAndQuietPassages()
    {
        var data = Enumerable.Repeat(.1f, 24000).ToArray();
        const int frame = 4096;
        data[2 * frame] = -1.6f;
        data[2 * frame + 1] = .8f;
        data[^1] = 1.07f;
        SoundDsp.Apply(data, 48000, new("peaks", 100), default);
        Assert.IsTrue(data.All(x => Math.Abs(x) <= .88001f));
        Assert.AreEqual(data[frame * 2] * -.5f, data[frame * 2 + 1], .000001f);
        Assert.IsTrue(data[frame * 2 - 2] < .1f && data[frame * 2 + 2] < .1f);
        Assert.AreEqual(.1f, data[0]);
        Assert.AreEqual(.1f, data[18000]);
    }

    [TestMethod]
    public void DeclipRepairsBothPolaritiesWithoutChangingAnIntactChannelOrLongPlateaus()
    {
        const int rate = 48000;
        var original = new float[rate * 2];
        var clipped = new float[rate * 2];
        for (int i = 0; i < rate; i++) {
            original[i * 2] = (float)(.86 * Tone(330, i, rate));
            clipped[i * 2] = Math.Clamp(original[i * 2], -.74f, .74f);
            original[i * 2 + 1] = clipped[i * 2 + 1] = (float)(.97 * Tone(443, i, rate));
        }
        var wet = clipped.ToArray();
        SoundDsp.Apply(wet, rate, new("declip", 100), default);
        double before = 0, after = 0;
        for (int i = 0; i < wet.Length; i += 2) {
            before += Math.Pow(clipped[i] - original[i], 2);
            after += Math.Pow(wet[i] - original[i], 2);
            Assert.AreEqual(original[i + 1], wet[i + 1]);
        }
        Assert.IsTrue(after < .8 * before);
        Assert.IsTrue(wet.Where((_, i) => i % 2 == 0).Any(x => x > .76f));
        Assert.IsTrue(wet.Where((_, i) => i % 2 == 0).Any(x => x < -.76f));
        var square = Enumerable.Range(0, 6000).Select(i => i % 1200 < 600 ? -1f : 1f).ToArray();
        var copy = square.ToArray();
        SoundDsp.Apply(copy, rate, new("declip", 100), default);
        CollectionAssert.AreEqual(square, copy);
    }

    [TestMethod]
    public void RepairsHandleTheFirstAndLastSampleAndNeverLeakIntoASilentChannel()
    {
        foreach (int rate in new[] { 8000, 44100, 384000 })
        foreach (string id in new[] { "hum", "lowcut", "peaks", "declip" })
        foreach (int frames in new[] { 1, 2, 4, 17, 4095, 4096, 4097, 8193 }) {
            var data = new float[frames * 2];
            data[0] = 1;
            data[^2] = -1;
            SoundDsp.Apply(data, rate, new(id, 100, MainsHz: 60), default);
            Assert.IsTrue(data.All(float.IsFinite));
            Assert.IsTrue(data.Where((_, i) => i % 2 == 1).All(x => x == 0));
            if (id == "peaks") Assert.IsTrue(data.All(x => Math.Abs(x) <= .88f));
        }
    }

    [TestMethod]
    public void RepairsAreReversibleAndLocal()
    {
        var source = Enumerable.Range(0, 36000).Select(i => (float)Math.Clamp(1.07 * Tone(303, i / 2, SoundWorkshopAudio.Rate), -1, 1)).ToArray();
        foreach (var id in new[] { "hum", "lowcut", "peaks", "declip" }) {
            var dry = source.ToArray();
            SoundDsp.Apply(dry, SoundWorkshopAudio.Rate, new(id, 0), default);
            SoundDsp.Apply(dry, SoundWorkshopAudio.Rate, new(id, 100, Enabled: false), default);
            CollectionAssert.AreEqual(source, dry);
            var plan = SoundPlan.Empty.Set([new(id, 100)], (3000, 13000), false);
            var wet = SoundRenderer.Render(dry, plan, 0, 18000, default).Samples;
            CollectionAssert.AreEqual(source[..6000], wet[..6000]);
            CollectionAssert.AreEqual(source[26000..], wet[26000..]);
            Assert.IsFalse(wet[6000..26000].SequenceEqual(source[6000..26000]));
            Assert.IsTrue(wet.All(float.IsFinite));
            if (id == "declip") Assert.IsTrue(wet.All(x => Math.Abs(x) <= 1));
            Assert.Throws<OperationCanceledException>(() => SoundDsp.Apply(dry, 44100, new(id, 100), new(true)));
        }
    }
}
