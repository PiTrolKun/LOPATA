using System.IO;
using AIHub.Controls;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashCoverTests
{
    private static MusicAudioTask TaskFor(MusicAudioTaskMode mode) => new()
    {
        Enabled = true, Mode = mode, SourceLyrics = "Слова образца",
        Source = new(Path.GetFullPath("test.wav")) { Start = 0, End = 12, Sha256 = new string('A', 64) }
    };

    [STATestMethod]
    public void FlashSettingsReachJobAndOnlyCoverUsesSourceDuration()
    {
        using var files = new MusicProjectTests.Files();
        using var view = new MusicWorkspaceControl(new MusicProjects(Path.Combine(files.Root, "projects")),
            new MusicGenerationJobs(Path.Combine(files.Root, "jobs")), new(Path.Combine(files.Root, "output.json")));
        var panel = view.Generation;
        panel.ConfigureVariation(MusicFlashCatalog.Variation, MusicFlashCatalog.Defaults());
        panel.AudioTask = TaskFor(MusicAudioTaskMode.Cover);
        Assert.IsTrue(panel.Options.AudioTask.Enabled);
        Assert.IsTrue(panel.Options.UsesSourceDuration);
        panel.AudioTask = TaskFor(MusicAudioTaskMode.StyleAndVoice);
        Assert.IsTrue(panel.Options.AudioTask.Enabled);
        Assert.IsFalse(panel.Options.UsesSourceDuration);
        panel.AudioTask = TaskFor(MusicAudioTaskMode.ReplaceMusic);
        Assert.IsFalse(panel.Options.AudioTask.Enabled);
    }

    [TestMethod]
    [DataRow(0, 5, true)]
    [DataRow(16, 27.44, true)]
    [DataRow(60, 90, true)]
    [DataRow(0, 4.99, false)]
    [DataRow(12, 42.01, false)]
    [DataRow(16, 15, false)]
    public void SampleBoundaries(double start, double end, bool valid)
    {
        if (valid) MusicAudioTask.ValidateFlashSample(start, end);
        else Assert.ThrowsExactly<InvalidDataException>(() => MusicAudioTask.ValidateFlashSample(start, end));
    }

    [TestMethod]
    public async Task CoverRequiresOwnCompleteScoreWithoutManualPlanSwitch()
    {
        var request = new MusicYueRequest("", "Новый текст", 3, 5, 45)
        {
            Expert = MusicFlashCatalog.Defaults(), AudioTask = TaskFor(MusicAudioTaskMode.Cover)
        };
        foreach (var abc in new[] { "", "X:1\nK:C\nCDEF", "X:1\nCDEF|" })
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MusicFlashRequest.CreateAsync(request with { Abc = abc }, false, default));
        const string score = "X:1\nK:Am\n\"Am\"ABcd|";
        var body = await MusicFlashRequest.CreateAsync(request with { Abc = score }, false, default);
        Assert.IsTrue(body["abc"]!.GetValue<bool>());
        Assert.AreEqual(score, body["score"]!.GetValue<string>());
        Assert.AreEqual("Новый текст", body["lyrics"]!.GetValue<string>());
        Assert.IsFalse(string.IsNullOrWhiteSpace(body["caption"]!.GetValue<string>()));
        Assert.IsFalse(body.ContainsKey("source_tokens"));
    }

    [TestMethod]
    public async Task VoiceSourceIsExclusiveAndRequiresBothSetsOfWords()
    {
        var sample = TaskFor(MusicAudioTaskMode.StyleAndVoice);
        var request = new MusicYueRequest("", "Новый текст", 3, 5, 45)
        {
            Expert = MusicFlashCatalog.Defaults(), AudioTask = sample
        };
        var body = await MusicFlashRequest.CreateAsync(request, false, default);
        Assert.IsFalse(body["abc"]!.GetValue<bool>());
        Assert.ThrowsExactly<InvalidDataException>(() => sample.Validate(MusicStudioRuntime.Variation));
        Assert.ThrowsExactly<InvalidDataException>(() => sample.Validate(MusicAceCatalog.Variation));
        foreach (var invalid in new[] { request with { Lyrics = " " }, request with { Abc = "K:C\nC|" },
            request with { AudioTask = sample with { SourceLyrics = "" } },
            request with { AudioTask = sample with { References = [sample.Source!] } } })
            await Assert.ThrowsExactlyAsync<InvalidDataException>(() => MusicFlashRequest.CreateAsync(invalid, false, default));
    }

    [TestMethod]
    public async Task PreviewDropsTheReferenceEvenWhenItEndsInsideABlock()
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        foreach (var count in new[] { 3000, 1840 })
        {
            writer.Write(count);
            writer.Write(10d);
            writer.Write(Enumerable.Repeat((byte)41, count * 4).ToArray());
        }
        stream.Position = 0;
        var worker = new MusicFlashWorker("");
        using var preview = new MemoryStream();
        double total = 0;
        worker.Preview += (block, duration, _) => { total = duration; preview.Write(block); };
        await worker.ReadPreviewAsync(stream, 2);
        Assert.AreEqual(4000L, preview.Length);
        Assert.AreEqual(9.92, total, .0001);
        Assert.AreEqual(0, (int)preview.ToArray()[0]);
        Assert.AreEqual(41, (int)preview.ToArray()[^1]);
    }
}
