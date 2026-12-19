using AIHub.Services;
using System.IO;

namespace AIHub.Tests;

[TestClass]
public sealed class SoundWorkshopTests
{
    const int Rate = SoundWorkshopAudio.Rate;

    [TestMethod]
    public void CardIsInAudioUtilitiesAndTagOpensTheSameScenario()
    {
        const string id = ScenarioNavigationCatalog.SoundWorkshop;
        var card = ScenarioNavigationCatalog.ScenarioCards("utilities_audio").Single(n => n.Id == id);
        Assert.IsTrue(card.IsAvailable && !card.IsPlaceholder);
        Assert.AreEqual(ScenarioNavigationCatalog.Utilities, ScenarioNavigationCatalog.Get(card.ParentId!).ParentId);
        Assert.AreEqual(card.EntryTargetId, ScenarioNavigationCatalog.GetTag(id).TargetId);
        Assert.IsTrue(card.RelatedIds.Contains(ScenarioNavigationCatalog.Music));
    }

    [TestMethod]
    public void LocalOverridesMergeInOrderAndCopyRescalesAllSections()
    {
        var gain = new SoundEffect("gain", 2);
        var drive = new SoundEffect("drive", 23);
        var tune = new SoundEffect("tune", 43, 40, 8, Locked: true);
        var plan = SoundPlan.Empty.Set([gain], null, true)
            .Set([drive], (100, 300), false)
            .Set([tune], (100, 300), false)
            .Set([gain with { Enabled = false }], (200, 400), false);
        Assert.HasCount(2, plan.Regions);
        CollectionAssert.AreEqual(new[] { tune, drive, gain }, plan.At(150));
        Assert.IsFalse(plan.At(250).Last().Enabled);
        CollectionAssert.AreEqual(new[] { gain }, plan.At(400));
        var pasted = SoundPlan.Empty.Paste(plan.Copy(100, 400), 500, 1100);
        foreach (int i in new[] { 100, 199, 200, 299, 300, 399 })
            CollectionAssert.AreEqual(plan.At(i), pasted.At(500 + (i - 100) * 2));
        Assert.IsEmpty(pasted.At(1100));
    }

    [TestMethod]
    public void WaveformAndSliderRampAtTheSameEdgesAndSourceStaysUntouched()
    {
        float[] dry = Enumerable.Repeat(.1f, 16000).ToArray();
        var plan = SoundPlan.Empty.Set([new("gain", 6)], (2000, 5000), false);
        var preview = SoundRenderer.Render(dry, plan, 1000, 6000, default);
        Assert.AreEqual(1000, preview.Start);
        Assert.AreEqual(6000, preview.End);
        Assert.IsTrue(dry.All(x => x == .1f));
        for (int i = preview.Start; i < preview.End; i++)
        {
            double weight = plan.DisplayValue("gain", i, Rate) / 6;
            double expected = .1 * (1 + weight * (Math.Pow(10, .3) - 1));
            Assert.AreEqual(expected, preview.Samples[2 * (i - preview.Start)], .000001);
        }
        Assert.AreEqual(0, plan.DisplayValue("gain", 2000, Rate));
        Assert.AreEqual(6, plan.DisplayValue("gain", 3000, Rate));
        Assert.AreEqual(0, plan.DisplayValue("gain", 4999, Rate));
        Assert.IsTrue(preview.Match < 1);
    }

    [TestMethod]
    public void SeekUsesOriginalModulationPhaseInThePreview()
    {
        var dry = Tone(218, Rate);
        var plan = new SoundPlan([new("robot", 58), new("double", 30)], []);
        var full = SoundRenderer.Render(dry, plan, 0, Rate, default);
        var excerpt = SoundRenderer.Render(dry, plan, 21000, 30000, default);
        for (int i = 0; i < excerpt.Samples.Length; i++)
            Assert.AreEqual(full.Samples[42000 + i], excerpt.Samples[i], 1e-6f);
    }

    [TestMethod]
    public void SignedAccompanimentOffsetRetainsEarlyAndLateAudio()
    {
        var take = new SoundTake([1, 2, 3, 4], [11, 12, 13, 14]);
        CollectionAssert.AreEqual(new float[] { 11, 12, 14, 16, 3, 4 }, take.Combine(take.Voice, -1));
        CollectionAssert.AreEqual(new float[] { 1, 2, 14, 16, 13, 14 }, take.Combine(take.Voice, 1));
    }

    [TestMethod]
    public void PlayerReadsSelectedLayerAndWrapsLoopWithoutOpeningDevice()
    {
        var take = new SoundTake([.1f, .2f, .3f, .4f], [.5f, .6f, .7f, .8f], [.9f, .8f, .7f, .6f]);
        using var player = new WorkshopPlayer(take) { Loop = (0, 2), Monitor = SoundMonitor.Music };
        float[] samples = [9, 9, 0, 0, 0, 0, 0, 0];
        player.TogglePlayback();
        Assert.AreEqual(6, player.Read(samples, 2, 6));
        CollectionAssert.AreEqual(new float[] { 9, 9, .5f, .6f, .7f, .8f, .5f, .6f }, samples);
        player.Monitor = SoundMonitor.Source;
        player.Read(samples, 0, 2);
        Assert.AreEqual(.7f, samples[0]);
        player.Monitor = SoundMonitor.Voice;
        player.Read(samples, 0, 2);
        Assert.AreEqual(.1f, samples[0]);
        player.Pause();
        player.Read(samples, 0, 8);
        Assert.IsTrue(samples.All(x => x == 0));
        Assert.AreEqual(1, player.Position);
    }

    [TestMethod]
    public void BeforeAndAfterCrossfadeWithoutChangingPositionOrExportLevel()
    {
        var take = new SoundTake(Enumerable.Repeat(.1f, 8000).ToArray(), []);
        var preview = new SoundPreview(0, Enumerable.Repeat(.4f, 8000).ToArray(), .25f);
        using var player = new WorkshopPlayer(take) { Preview = preview };
        var samples = new float[2048];
        player.TogglePlayback();
        player.Read(samples, 0, samples.Length);
        Assert.IsTrue(samples[0] > .1f && samples[0] < .11f);
        Assert.AreEqual(.4f, samples[^1], .0001f);
        player.Before = true;
        player.Read(samples, 0, samples.Length);
        Assert.AreEqual(.1f, samples[^1], .0001f);
        player.Before = false;
        player.Match = true;
        player.Read(samples, 0, samples.Length);
        Assert.AreEqual(.1f, samples[^1], .0001f);
        Assert.AreEqual(3072, player.Position);
        Assert.IsTrue(preview.Samples.All(x => x == .4f));
    }

    [TestMethod]
    public void RegistrationIsIdempotentAndDraftDoesNotReplaceSavedProject()
    {
        var dir = Directory.CreateTempSubdirectory("Мастерская звука ");
        try
        {
            var root = dir.FullName;
            var source = new SoundWorkshopSource("тот же проект", "Тест_5", "песня.wav", "голос.wav",
                "музыка.wav", 2.5, LanguageSeed: 4321, SoundSeed: 1234);
            SoundWorkshopStore.Register(source, root);
            var project = SoundWorkshopStore.Get(source.Id, root: root)!;
            Assert.AreEqual((int)(2.5 * Rate), project.Position);
            var preset = new SoundPreset("Мягко / слегка", [new("tune", 42, 25, 4, Locked: true)]);
            SoundWorkshopStore.SavePreset(preset, root);
            var draft = project with { Plan = new SoundPlan(preset.Effects, [], -123), LoopStart = 50, LoopEnd = 400 };
            SoundWorkshopStore.Save(draft, true, root);
            Assert.IsEmpty(SoundWorkshopStore.Get(source.Id, root: root)!.Plan.Global);
            Assert.AreEqual(-123, SoundWorkshopStore.Get(source.Id, true, root)!.Plan.Offset);
            SoundWorkshopStore.Save(draft, false, root);
            SoundWorkshopStore.Register(source, root);
            Assert.IsNull(SoundWorkshopStore.Get(source.Id, true, root));
            var final = SoundWorkshopStore.List<SoundProject>(out int errors, root).Single();
            Assert.AreEqual(0, errors);
            Assert.AreEqual(source, final.Source);
            Assert.AreEqual(400, final.LoopEnd);
            CollectionAssert.AreEqual(preset.Effects, final.Plan.Global);
            File.WriteAllText(Path.Combine(root, "Presets", "bad.json"), "{");
            var loaded = SoundWorkshopStore.List<SoundPreset>(out errors, root).Single();
            Assert.AreEqual(1, errors);
            CollectionAssert.AreEqual(preset.Effects, loaded.Effects);
            Assert.IsFalse(dir.EnumerateFiles("*.writing", SearchOption.AllDirectories).Any());
        }
        finally { dir.Delete(true); }
    }

    [TestMethod]
    public void EveryToolIsFiniteNeutralWhenDisabledAndCancellable()
    {
        var dry = Tone(220, Rate);
        var cancelled = new CancellationToken(true);
        foreach (var tool in SoundTool.All)
        {
            var work = (float[])dry.Clone();
            var effect = tool.Create();
            SoundDsp.Apply(work, Rate, effect with { Value = 0 }, default);
            SoundDsp.Apply(work, Rate, effect with { Enabled = false }, default);
            Assert.IsTrue(work.SequenceEqual(dry), tool.Id);
            Assert.Throws<OperationCanceledException>(() => SoundDsp.Apply(work, Rate, effect, cancelled));
            SoundDsp.Apply(work, Rate, effect, default);
            Assert.IsTrue(work.All(float.IsFinite), tool.Id);
            float[] tiny = [0, 0];
            SoundDsp.Apply(tiny, Rate, effect, default);
            Assert.IsTrue(tiny.All(v => v == 0), tool.Id);
        }
    }

    [TestMethod]
    public void TunerHonoursStrengthKeyAndOriginalClock()
    {
        foreach (int rate in new[] { 8000, Rate, 48000, 96000 })
        {
            CheckPitch(433, 440, new("tune", 100, 100), rate);
            CheckPitch(433, Math.Sqrt(433 * 440), new("tune", 50, 25), rate);
            CheckPitch(423, 415.305, new("tune", 100, 100), rate);
            CheckPitch(423, 440, new("tune", 100, 100, 0), rate);
            CheckPitch(423, 415.305, new("tune", 100, 100, 12), rate);
            CheckPitch(220, 440, new("pitch", 12), rate);
            CheckPitch(220, 110, new("pitch", -12), rate);
            CheckPitch(220, 220, new("formant", 80), rate);
        }
    }

    [TestMethod]
    public void ImpulseRepairIgnoresSmoothNeighboursAndNoiseControlAttenuatesPauses()
    {
        var input = new float[Rate * 2];
        input[156] = -.77f;
        input[157] = .94f;
        SoundDsp.Apply(input, Rate, new("clicks", 100), default);
        Assert.IsTrue(input.All(v => v == 0));
        input = Tone(220, Rate);
        var copy = (float[])input.Clone();
        SoundDsp.Apply(input, Rate, new("clicks", 100), default);
        Assert.IsTrue(input.SequenceEqual(copy));
        Array.Fill(input, .001f);
        SoundDsp.Apply(input, Rate, new("denoise", 100), default);
        Assert.IsTrue(input[^1] < .0001f);
    }

    static float[] Tone(double frequency, int rate)
    {
        var samples = new float[2 * rate];
        for (int i = 0; i < rate; i++)
            samples[2 * i] = samples[2 * i + 1] = (float)(.3 * Math.Sin(Math.Tau * frequency * i / rate));
        return samples;
    }

    static void CheckPitch(double original, double expected, SoundEffect effect, int rate)
    {
        var samples = Tone(original, rate);
        SoundDsp.Apply(samples, rate, effect, default);
        var crossings = new List<double>();
        for (int frame = rate / 4; frame < 3 * rate / 4; frame++)
        {
            float l = samples[2 * frame - 2], r = samples[2 * frame];
            if (l <= 0 && r > 0) crossings.Add(frame - r / (r - l));
        }
        double hz = (crossings.Count - 1) * rate / (crossings[^1] - crossings[0]);
        Assert.AreEqual(expected, hz, .5, $"{effect}, {rate} Hz");
    }
}
