using System.IO;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashWorkerTests
{
    private static MusicYueRequest Request() => new("warm acoustic pop, expressive female vocal",
        "[verse]\nУтро над рекой, город просыпается.\nВетер за окном музыкой становится.\n[chorus]\nЗдравствуй, новый день!\nЗдравствуй, новый день!", 123, 456, 45)
        { Expert = MusicFlashCatalog.Defaults(), UseNativeDurationPolicy = true };

    [TestMethod]
    public void FlashRejectsCpuAndDistinguishesCapacityFromUnavailableHardware()
    {
        Assert.AreEqual(MusicFlashGpu.NoGpu, MusicFlashGpu.Rejection(70, false, false)?.Message);
        Assert.AreEqual(MusicFlashGpu.SongMemory, MusicFlashGpu.Rejection(71, false, false)?.Message);
        Assert.AreEqual(MusicFlashGpu.ScoreMemory, MusicFlashGpu.Rejection(71, true, false)?.Message);
        Assert.AreEqual(MusicFlashGpu.Update, MusicFlashGpu.Rejection(1, false, true)?.Message);
        Assert.IsNull(MusicFlashGpu.Rejection(1, false, false));
        Assert.IsNull(MusicFlashGpu.Rejection(0, false, true));
        Assert.IsFalse(MusicFlashGpu.IsStatusKey("Music.Flash.PlaybackFailed"));
        foreach (var language in new[] { "ru", "en" })
        {
            var l = new LocalizationService();
            l.Load(language);
            foreach (var key in new[] { MusicFlashGpu.NoGpu, MusicFlashGpu.SongMemory, MusicFlashGpu.ScoreMemory, MusicFlashGpu.Update })
            {
                Assert.IsTrue(MusicFlashGpu.IsStatusKey(key));
                Assert.AreNotEqual(key, l.T(key));
                Assert.IsFalse(string.IsNullOrWhiteSpace(l.T(key)));
            }
        }
    }

    [TestMethod]
    public async Task NativeRequestIncludesIndependentSeedsAndOptionalScore()
    {
        var request = Request();
        var body = await MusicFlashRequest.CreateAsync(request, false, default);
        Assert.AreEqual(request.Style, body["caption"]!.GetValue<string>());
        Assert.AreEqual(request.Lyrics, body["lyrics"]!.GetValue<string>());
        Assert.AreEqual(123, body["lm_seed"]!.GetValue<int>());
        Assert.AreEqual(456, body["seed"]!.GetValue<int>());
        Assert.AreEqual("wav16", body["output_format"]!.GetValue<string>());
        Assert.IsFalse(body["abc"]!.GetValue<bool>());
        var plan = await MusicFlashRequest.CreateAsync(request with { DurationAutomatic = true }, true, default);
        Assert.IsTrue(plan["abc"]!.GetValue<bool>());
        Assert.AreEqual(-1, plan["duration"]!.GetValue<int>());
    }

    [TestMethod]
    [DataRow("", false)]
    [DataRow(" \t", true)]
    [DataRow("\uFEFF", false)]
    public async Task LyricsAloneHaveACaptionWithoutChangingTheJob(string style, bool score)
    {
        var input = Request() with { Style = style, Wishes = MusicWishSnapshot.Capture(new()), DurationAutomatic = true };
        var body = await MusicFlashRequest.CreateAsync(input, score, default);
        Assert.IsFalse(string.IsNullOrWhiteSpace(body["caption"]!.GetValue<string>().TrimStart('\uFEFF')));
        Assert.AreEqual(input.Lyrics, body["lyrics"]!.GetValue<string>());
        Assert.AreEqual(style, input.Style);
        Assert.AreEqual(0, input.Wishes.Selections.Count);
    }

    [TestMethod]
    public async Task MissingStyleRetainsSavedGenreAndInstrumentalMode()
    {
        var wishes = new MusicPreferences();
        wishes.Select("genres", ["Punk Rock"]);
        var request = Request() with { Style = "", Wishes = MusicWishSnapshot.Capture(wishes) };
        var vocal = await MusicFlashRequest.CreateAsync(request, false, default);
        Assert.AreEqual("Punk Rock", vocal["caption"]!.GetValue<string>());
        wishes.Instrumental = true;
        var music = await MusicFlashRequest.CreateAsync(request with { Wishes = MusicWishSnapshot.Capture(wishes) }, false, default);
        Assert.AreEqual("Punk Rock, instrumental, no vocals", music["caption"]!.GetValue<string>());
        Assert.AreEqual("", music["lyrics"]!.GetValue<string>());
    }

    [TestMethod]
    public async Task RejectsTruncatedPreviewAndPreservesSamples()
    {
        var worker = new MusicFlashWorker("");
        byte[]? received = null;
        worker.Preview += (block, _, _) => received = block;
        using var pipe = new MemoryStream();
        using var writer = new BinaryWriter(pipe);
        writer.Write(1); writer.Write(45d); writer.Write(0x04030201);
        pipe.Position = 0;
        await worker.ReadPreviewAsync(pipe);
        CollectionAssert.AreEqual(new byte[] { 1, 2, 3, 4 }, received);
        pipe.SetLength(pipe.Length - 1);
        pipe.Position = 0;
        await Assert.ThrowsExactlyAsync<EndOfStreamException>(() => worker.ReadPreviewAsync(pipe));
    }

    [TestMethod]
    [DataRow(259)]
    [DataRow(260)]
    [DataRow(328)]
    public void ModelPathsUseUnicodeExtendedSyntax(int length)
    {
        const string prefix = @"D:\Музыка и модели\";
        const string suffix = @"\дубль\пример.gguf";
        var value = prefix + new string('я', 180) + @"\" + new string('ч', length - 181 - prefix.Length - suffix.Length) + suffix;
        var path = MusicFlashWorker.NativePath(value);
        Assert.AreEqual(@"\\?\" + value, path);
        Assert.AreEqual(path, MusicFlashWorker.NativePath(path));
    }

    // Explicit, local start check only. Uses installed weights and the production audio pipe.
    [TestMethod, TestCategory("Physical")]
    public async Task InstalledFlashStarts()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_CHECK_FLASH_START");
        if (string.IsNullOrEmpty(root)) Assert.Inconclusive("Set LOPATA_CHECK_FLASH_START to the configured models folder.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        using var operation = ComponentAudit.CaptureOperation();
        using var preparation = new MusicPreparationService { Variation = MusicFlashCatalog.Variation };
        var card = (await preparation.CheckAsync(root, null, deadline.Token)).Single();
        Assert.AreEqual(ManagedModelStatuses.Installed, card.Status, card.LastError);
        var worker = new MusicFlashWorker(root);
        var samples = 0;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
        worker.Log += line => Console.WriteLine(line);
        worker.Preview += (block, _, _) =>
        {
            if (block.Any(x => x != 0)) samples += block.Length / 4;
            if (samples >= 4800) stop.Cancel();
        };
        var jobs = MusicGenerationJobs.Default;
        var input = Request() with { Style = "", DurationAutomatic = true };
        if (Environment.GetEnvironmentVariable("LOPATA_CHECK_FLASH_JOB") is { Length: > 0 } saved)
        {
            var job = System.Text.Json.JsonSerializer.Deserialize<MusicGenerationJob>(await File.ReadAllTextAsync(saved))!;
            Assert.AreEqual(MusicFlashCatalog.Variation, job.Variation);
            input = MusicGenerationRunner.BuildRequest(job, job.Variants[0]);
        }
        var id = Guid.NewGuid().ToString("N");
        var request = jobs.StagePath(id, ".json");
        var output = jobs.StagePath(id, ".wav");
        try
        {
            try { await worker.SynthesizeAsync(card.InstallDirectory, card.InstallDirectory, input, request, output, stop.Token); }
            catch (OperationCanceledException) when (samples >= 4800 && !deadline.IsCancellationRequested) { }
            Console.WriteLine($"ACE Music Flash started on {worker.LastHardware}, {samples} non-silent preview frames.");
            Assert.IsTrue(samples >= 4800);
            Assert.IsFalse(string.IsNullOrEmpty(worker.LastHardware));
        }
        finally
        {
            foreach (var file in new[] { request, output, Path.ChangeExtension(output, ".json"),
                Path.ChangeExtension(output, ".vae"), Path.ChangeExtension(output, ".replay.json") })
                File.Delete(file);
        }
    }
}
