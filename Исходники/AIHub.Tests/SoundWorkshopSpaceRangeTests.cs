using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundWorkshopSpaceRangeTests
{
    const int Rate = 12000;

    static float[] Phrase()
    {
        var samples = new float[4 * Rate];
        for (int i = 0; i < samples.Length / 2; i++)
        {
            double time = Math.Tau * i / Rate;
            if (i % 3000 >= 2000) continue;
            samples[2 * i] = .25f * (float)Math.Sin(171 * time);
            samples[2 * i + 1] = .2f * (float)Math.Sin(217 * time);
        }
        return samples;
    }

    [TestMethod]
    public void ExtendedControlsChangeTheSignalBeyondSimpleAmplification()
    {
        foreach (var id in new[] { "choir", "double", "echo", "reverb", "width", "pingpong",
                                   "phaser", "flanger", "tremolo", "autopan", "attack" })
        {
            var previous = Phrase();
            SoundDsp.Apply(previous, Rate, new(id, 100), default);
            foreach (int value in new[] { 150, 200 })
            {
                var next = Phrase();
                SoundDsp.Apply(next, Rate, new(id, value), default);
                Assert.IsTrue(next.All(x => float.IsFinite(x) && Math.Abs(x) < 2), id);
                // If only the level changed, a scaled copy would have zero residual energy.
                double a = 0, b = 0, ab = 0;
                for (int i = 0; i < next.Length; i++)
                {
                    a += (double)previous[i] * previous[i];
                    b += (double)next[i] * next[i];
                    ab += (double)previous[i] * next[i];
                }
                Assert.IsTrue(b - ab * ab / a > .0001 * b, $"{id} {value}");
                previous = next;
            }
        }
    }

    [TestMethod]
    public void NegativeWidthNarrowsToTheExactStereoAverage()
    {
        float[] source = [.75f, -.25f, -.5f, .5f, .125f, .125f];
        var half = source.ToArray();
        SoundDsp.Apply(half, Rate, new("width", -50), default);
        CollectionAssert.AreEqual(new[] { .5f, 0, -.25f, .25f, .125f, .125f }, half);
        SoundDsp.Apply(source, Rate, new("width", -100), default);
        CollectionAssert.AreEqual(new[] { .25f, .25f, 0, 0, .125f, .125f }, source);
    }

    [TestMethod]
    public void NegativeAttackSoftensFurtherWithoutInvertingPolarity()
    {
        var soft = Enumerable.Repeat(.25f, Rate).ToArray();
        var softer = soft.ToArray();
        SoundDsp.Apply(soft, Rate, new("attack", -100), default);
        SoundDsp.Apply(softer, Rate, new("attack", -200), default);
        Assert.IsTrue(softer[50] < soft[50] / 2);
        Assert.IsTrue(softer.All(x => x >= 0 && x <= .25f));
        Assert.AreEqual(.25f, softer[^1], .0001f);
    }

    [TestMethod]
    public void SquareModulationHasFlatPlateausAndKeepsStereoPower()
    {
        var gate = Enumerable.Repeat(.25f, Rate).ToArray();
        var pan = gate.ToArray();
        SoundDsp.Apply(gate, Rate, new("tremolo", 200, Beats:1), default);
        SoundDsp.Apply(pan, Rate, new("autopan", 200, Beats:1), default);
        for (int i = 0; i < gate.Length; i += 2)
        {
            Assert.IsTrue(gate[i] >= 0 && gate[i] <= .25f);
            Assert.AreEqual(.125f, pan[i]*pan[i] + pan[i+1]*pan[i+1], .000001f);
        }
        Assert.IsTrue(gate.Count(x => x == 0) > .4 * gate.Length);
        Assert.IsTrue(pan.Count(x => x == 0) > .4 * pan.Length);
    }

    [TestMethod]
    public void BeatDelaySupportsBothTempoExtremesAndSubsampleAdjustments()
    {
        foreach (int bpm in new[] { 20, 360 })
        {
            var effect = new SoundEffect("pingpong", 200, Bpm:bpm, Beats:1);
            int interval = Rate * 60 / bpm;
            Assert.AreEqual(4 * interval, SoundDsp.RepeatTail(Rate, effect));
            var samples = new float[8 * interval + 2];
            samples[0] = samples[1] = .5f;
            SoundDsp.Apply(samples, Rate, effect, default);
            Assert.IsTrue(samples[2 * interval] > .2f && samples[2 * interval + 1] == 0);
            Assert.IsTrue(samples[8 * interval + 1] > .1f && samples[8 * interval] == 0);
        }

        var tiny = new SoundEffect("pingpong", 100, Bpm:120.001, Beats:1);
        var pulse = new float[2 * (Rate / 2 + 1)];
        pulse[0] = pulse[1] = .5f;
        SoundDsp.Apply(pulse, Rate, tiny, default);
        double advance = Rate / 2d - Rate * 60d / tiny.Bpm;
        Assert.AreEqual(advance, pulse[Rate - 2] / (double)(pulse[Rate - 2] + pulse[Rate]), .000001);
    }

    [TestMethod]
    public void ShortPreviewIncludesFourthRepeatAtSlowFractionalTempo()
    {
        const int rate = SoundWorkshopAudio.Rate;
        const int start = 13 * rate, end = start + 80;
        var source = new float[2 * end];
        var effect = new SoundEffect("pingpong", 200, Bpm:20.001, Beats:1);
        int impulse = start + 40 - (int)Math.Ceiling(4 * rate * 60d / effect.Bpm);
        source[2 * impulse] = source[2 * impulse + 1] = .5f;
        var plan = new SoundPlan([effect], []);
        var full = SoundRenderer.Render(source, plan, 0, end, default);
        var preview = SoundRenderer.Render(source, plan, start, end, default);
        Assert.IsTrue(preview.Samples[79] + preview.Samples[81] > .1f);
        Assert.IsTrue(full.Samples.AsSpan(2 * start).SequenceEqual(preview.Samples));
    }

    [TestMethod]
    public void FullRoomFeedbackDecaysAfterAnImpulse()
    {
        var impulse = new float[8 * Rate];
        impulse[0] = .5f;
        SoundDsp.Apply(impulse, Rate, new("reverb", 200), default);
        Assert.IsTrue(impulse.Skip(Rate / 20).Any(x => Math.Abs(x) > .01f));
        Assert.IsTrue(impulse.Skip(6 * Rate).All(x => Math.Abs(x) < .00001f));
    }
}
