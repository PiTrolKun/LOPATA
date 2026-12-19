using AIHub.Services;
using System.Text.Json;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundWorkshopMixTests
{
    [TestMethod]
    public void RangesAreImmutableAndOnlyOverrideTheSelectedFrames()
    {
        const SoundBus bus = SoundBus.Music;
        var initial = SoundMix.Default.WithVolume(bus, 77.6534, null);
        var outer = initial.WithVolume(bus, 120.125, (-2000, 4000));
        var inner = outer.WithVolume(bus, 30, (0, 2000));
        Assert.AreEqual(100, SoundMix.Default.VolumeAt(bus, null));
        Assert.AreEqual(77.653, initial.VolumeAt(bus, 500));
        Assert.AreEqual(120.125, outer.VolumeAt(bus, 500));
        Assert.AreEqual(120.125, inner.VolumeAt(bus, -1));
        Assert.AreEqual(30, inner.VolumeAt(bus, 0));
        Assert.AreEqual(30, inner.VolumeAt(bus, 1999));
        Assert.AreEqual(120.125, inner.VolumeAt(bus, 2000));
        Assert.AreEqual(77.653, inner.VolumeAt(bus, 4000));
        Assert.AreEqual(77.653, inner.VolumeAt(bus, null));
        Assert.AreEqual(100, inner.VolumeAt(SoundBus.Voice, 1000));
        Assert.AreEqual(inner, inner.WithVolume(bus, 30, (0, 2000)));
        Assert.AreEqual(.77653f, inner.GainsAt(-2000).Music, 1e-6f);
        Assert.AreEqual(1.20125f, inner.GainsAt(0).Music, 1e-6f);
        Assert.AreEqual(.3f, inner.GainsAt(1000).Music, 1e-6f);
        Assert.AreEqual(.3f, inner.GainsAt(2000).Music, 1e-6f);
        Assert.AreEqual(.77653f, inner.GainsAt(3999).Music, 1e-6f);
        Assert.IsTrue(inner.GainsAt(200).Music is > .3f and < 1.2f);
    }

    [TestMethod]
    public void CurvesHoldBothEndsAndDoNotExposeProjectData()
    {
        const SoundBus bus = SoundBus.Master;
        FadePoint[] points = [new(10, 90), new(-10, 15), new(10, 85)];
        var levels = SoundMix.Default.WithCurve(bus, points);
        points[1] = new(0, 100);
        levels.Curve(bus)[0] = new(0, 100);
        CollectionAssert.AreEqual(new FadePoint[] { new(-10, 15), new(10, 85) }, levels.Curve(bus));
        Assert.AreEqual(15, levels.FadeAt(bus, -99));
        Assert.AreEqual(50, levels.FadeAt(bus, 0));
        Assert.AreEqual(85, levels.FadeAt(bus, 120000));
        Assert.AreEqual(100, levels.FadeAt(SoundBus.Music, 10));
        Assert.AreEqual(100, levels.WithCurve(bus, []).FadeAt(bus, 0));
        Assert.AreEqual(200, levels.WithVolume(bus, 350, null).VolumeAt(bus, null));
        Assert.AreEqual(0, levels.WithVolume(bus, -1, null).VolumeAt(bus, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => levels.WithVolume(bus, double.NaN, null));
        Assert.Throws<ArgumentOutOfRangeException>(() => levels.WithCurve(bus, [new(1, double.PositiveInfinity)]));
    }

    [TestMethod]
    public void PlanRoundTripRetainsTheMixAndLegacyProjectsDefaultToUnity()
    {
        var old = JsonSerializer.Deserialize<SoundPlan>("""{"Global":[],"Regions":[],"Offset":0}""")!;
        Assert.AreSame(SoundMix.Default, old.Levels);
        var plan = old with
        {
            Mix = old.Levels.WithCurve(SoundBus.Master, [new(-250, 50), new(250, 100)])
                .WithVolume(SoundBus.Voice, 177.089, null).WithVolume(SoundBus.Music, 0, (-90, 100))
        };
        Assert.AreEqual(old, plan.VoicePlan);
        var restored = JsonSerializer.Deserialize<SoundPlan>(JsonSerializer.Serialize(plan))!;
        Assert.AreEqual(177.089, restored.Levels.VolumeAt(SoundBus.Voice, null));
        Assert.AreEqual(0, restored.Levels.VolumeAt(SoundBus.Music, 0));
        Assert.AreEqual(75, restored.Levels.FadeAt(SoundBus.Master, 0));
    }

    [TestMethod]
    public void FadersWorkOutsidePreviewAndBypassLeavesTheOriginalMix()
    {
        var take = new SoundTake(Repeat(.2f, 20), Repeat(.3f, 20), Repeat(.7f, 20));
        var levels = SoundMix.Default.WithVolume(SoundBus.Voice, 150, null)
            .WithVolume(SoundBus.Music, 50, null).WithCurve(SoundBus.Master, [new(0, 50)]);
        using var player = new WorkshopPlayer(take) { Levels = levels, Preview = new(15, [.1f, .1f], 1), Match = true };
        player.TogglePlayback();
        Assert.AreEqual(.225f, Read(SoundMonitor.Together), 1e-6f);
        Assert.AreEqual(.15f, Read(SoundMonitor.Voice), 1e-6f);
        Assert.AreEqual(.075f, Read(SoundMonitor.Music), 1e-6f);
        Assert.AreEqual(.7f, Read(SoundMonitor.Source), 1e-6f);
        player.Before = true;
        Assert.AreEqual(.5f, Read(SoundMonitor.Together), 1e-6f);
        Assert.AreEqual(.3f, Read(SoundMonitor.Music), 1e-6f);
        player.Before = false;
        player.Levels = levels.WithVolume(SoundBus.Master, 0, null);
        Assert.AreEqual(0f, Read(SoundMonitor.Together));

        float Read(SoundMonitor mode)
        {
            player.Monitor = mode;
            var frame = new float[2];
            player.Read(frame, 0, 2);
            return frame[0];
        }
    }

    [TestMethod]
    public void PlaybackAndExportsShareASignedClockAcrossMusicOnlySections()
    {
        var take = new SoundTake(Repeat(.1f, 4), Repeat(.25f, 9));
        var levels = SoundMix.Default.WithVolume(SoundBus.Music, 150, null)
            .WithCurve(SoundBus.Voice, [new(0, 30), new(3, 60)])
            .WithCurve(SoundBus.Music, [new(-2, 0), new(2, 100)])
            .WithCurve(SoundBus.Master, [new(-2, 100), new(10, 50)]);
        foreach (int offset in new[] { -2, 0, 2 })
        {
            var input = take.Voice.ToArray();
            SoundOutputAudio Output(SoundOutput output) =>
                take.PrepareOutput(input, levels, offset, output, true, default);
            var pair = Output(SoundOutput.Pair);
            var mix = Output(SoundOutput.Mix);
            var clip = Output(SoundOutput.Clip);
            var voice = Output(SoundOutput.Voice);
            using var player = new WorkshopPlayer(take)
            {
                Offset = offset, Position = take.Start(offset), Levels = levels
            };
            player.TogglePlayback();
            var heard = new float[(take.End(offset) - take.Start(offset)) * 2];
            player.Read(heard, 0, heard.Length);
            CollectionAssert.AreEqual(heard, mix.Audio);
            CollectionAssert.AreEqual(heard, clip.Audio);
            Assert.AreEqual(heard.Length, pair.Music!.Length);
            Assert.AreEqual(heard.Length, pair.Audio.Length);
            Assert.AreEqual(take.Voice.Length, voice.Audio.Length);
            for (int i = 0; i < heard.Length; i++)
                Assert.AreEqual(heard[i], pair.Audio[i] + pair.Music[i], 1e-6f);
            Assert.AreEqual(.25f * 1.5f * (float)(levels.FadeAt(SoundBus.Master, 8 + offset) / 100),
                pair.Music[^1], 1e-6f);
            Assert.AreEqual(.1f * .3f * (float)(levels.FadeAt(SoundBus.Master, 0) / 100), voice.Audio[0], 1e-6f);
            CollectionAssert.AreEqual(take.Voice, input);
        }
    }

    [TestMethod]
    public void PairPassesThroughUnchangedBackingAndProtectsBothChannelsOnOverload()
    {
        var take = new SoundTake(Repeat(.1f, 30), Repeat(.8f, 30));
        var plan = SoundMix.Default.WithVolume(SoundBus.Voice, 40, null);
        SoundOutputAudio Pair(SoundMix levels, bool sameFormat = true) =>
            take.PrepareOutput(take.Voice, levels, 0, SoundOutput.Pair, sameFormat, default);
        Assert.IsNull(Pair(plan).Music);
        Assert.IsNull(Pair(plan.WithCurve(SoundBus.Master, [new(0, 100), new(15, 100)])).Music);
        CollectionAssert.AreEqual(take.Music, Pair(plan, false).Music!);
        var boosted = Pair(plan.WithVolume(SoundBus.Music, 200, null));
        Assert.AreEqual(1.6f, boosted.Peak, 1e-6f);
        boosted.Reduce(.98f / boosted.Peak, default);
        Assert.AreEqual(.98f, boosted.Music![0], 1e-6f);
        Assert.AreEqual(.04f * .98f / 1.6f, boosted.Audio[0], 1e-6f);
        Assert.AreEqual(.8f, take.Music[0]);
        Assert.AreEqual(.1f, take.Voice[0]);
        Assert.Throws<OperationCanceledException>(() =>
            take.PrepareOutput(take.Voice, plan, 0, SoundOutput.Voice, false, new CancellationToken(true)));
    }

    static float[] Repeat(float value, int frames) => Enumerable.Repeat(value, 2 * frames).ToArray();
}
