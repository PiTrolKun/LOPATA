using System.Globalization;
using System.Security.Cryptography;
using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.SongClip.Credits;
using AIHub.Services.VideoEditor;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipCreditsTests
{
    private static Func<string, string> Localize()
    {
        var languages = new LocalizationService();
        languages.Load("ru");
        return languages.T;
    }

    [TestMethod]
    public void ParallelCreditsKeepTheFramesInOrderAndStopOnFailure()
    {
        Assert.AreEqual(1, CreditRenderer.Concurrency(32, 0));
        Assert.AreEqual(1, CreditRenderer.Concurrency(1, 16L << 30));
        Assert.AreEqual(2, CreditRenderer.Concurrency(16, 512L << 20));
        Assert.AreEqual(8, CreditRenderer.Concurrency(32, 16L << 30));
        var plan = CreditPlan.Create(new("Исполнители\nАлина\nИлья", "", "Видео собрано в\nLOPATA", ""), 200);
        static string[] Render(CreditSequence plan, int slots)
        {
            var hashes = new List<string>();
            CreditRenderer.Draw(plan, b => hashes.Add(Convert.ToHexString(SHA256.HashData(b.GetPixelSpan()))), default, slots);
            return hashes.ToArray();
        }
        var original = Render(plan, 1);
        Assert.AreEqual(plan.Frames, original.Length);
        CollectionAssert.AreEqual(original, Render(plan, 4));
        int count = 0;
        using var stop = new CancellationTokenSource();
        Assert.ThrowsExactly<OperationCanceledException>(() =>
            CreditRenderer.Draw(plan, _ => { if (++count == 3) stop.Cancel(); }, stop.Token, 4));
        Assert.AreEqual(3, count);
        Assert.ThrowsExactly<IOException>(() =>
            CreditRenderer.Draw(plan, _ => throw new IOException("closed pipe"), default, 4));
    }

    [TestMethod]
    public void SliderAffectsOnlyTheReadingTime()
    {
        var text = new CreditText("Группа\nLUNA\n\nИсполнители\nИван Лунёв\nСветлана Рябова", "", "Видео собрано в\nLOPATA", "");
        var normal = CreditPlan.Create(text, 100);
        var slow = CreditPlan.Create(text, 50);
        var fast = CreditPlan.Create(text, 200);
        Assert.AreEqual(48, normal.Cards.First().Hold);
        Assert.AreEqual(75, normal.Cards[1].Hold);
        Assert.AreEqual(96, slow.Cards[0].Hold);
        Assert.AreEqual(24, fast.Cards[0].Hold);
        CollectionAssert.AreEqual(slow.Cards.Select(c => c.Build).ToArray(), fast.Cards.Select(c => c.Build).ToArray());
        Assert.IsTrue(slow.Frames > normal.Frames && normal.Frames > fast.Frames);
        Assert.AreEqual(normal.Frames, CreditPlan.Create(text with { Artists = " \n\n" + text.Artists + "\n   \n" }, 100).Frames);
        Assert.AreEqual(0, CreditPlan.Create(new(" ", "", "\n", ""), 100).Frames);
        var longName = string.Concat(Enumerable.Repeat("Ёе\u0301ю", 70));
        var names = CreditPlan.Create(new(longName, "", "", ""), 100);
        Assert.AreEqual(210, names.Cards.Sum(s => s.Symbols));
        Assert.AreEqual(longName, string.Concat(names.Cards.Select(c => c.Title + c.Lower + c.Note)));
    }

    [TestMethod]
    public void ReadsSongAndVideoSeparatelyAndDoesNotCreditAnEncoderAsComposer()
    {
        var t = Localize();
        var tags = new Dictionary<string, string>
        {
            ["ARTIST"] = "Группа LUNA/Оля/Вера/Дима/Анна/Денис", ["performer:guitar"] = "Денис",
            ["album"] = "Путь", ["title"] = "Небо", ["encoded_by"] = "LOPATA", ["LOPATA_JOB"] = "private",
            ["lyrics"] = "НЕ ВКЛЮЧАТЬ", ["LOPATA_STYLE"] = "НЕ ВКЛЮЧАТЬ", ["test"] = "custom"
        };
        var video = new OutputProvenance { Models = [new("id", "Image engine", "1.2", "image role")], ModelHistory = "VOVR V1" }.Json();
        var first = CreditMetadata.Create(tags, video, null, t);
        Assert.IsFalse(first.Text.Song.Contains("LOPATA"));
        Assert.IsFalse(first.Text.Song.Contains("НЕ ВКЛЮЧАТЬ"));
        Assert.AreEqual("custom", first.Extra["test"]);
        Assert.AreEqual(2, first.Extra.Count);
        Assert.IsTrue(first.Extra.ContainsKey("Стиль"));
        StringAssert.Contains(first.Text.Artists, "Дима");
        StringAssert.Contains(first.Text.Artists, "guitar\nДенис");
        StringAssert.Contains(first.Text.Video, "Видео собрано в\nLOPATA");
        StringAssert.Contains(first.Text.Video, "Image engine · 1.2");
        StringAssert.Contains(first.Text.Video, "VOVR V1");
        Assert.AreEqual("", first.Text.Computer);
        tags["LOPATA_MODEL"] = "Song engine";
        tags["LOPATA_VERSION"] = "0.11.55-dev";
        tags["LOPATA_HYBRID_ROLES"] = """{"composition":{"model":"bf16"},"style":null}""";
        var second = CreditMetadata.Create(tags, "bad json", null, t);
        StringAssert.Contains(second.Text.Song, "Песня создана в\nLOPATA");
        StringAssert.Contains(second.Text.Song, "Song engine");
        StringAssert.Contains(second.Text.Song, "YuE2");
        Assert.IsFalse(second.Text.Video.Contains("Song engine"));
        tags["LOPATA_AUDIO_OPERATION"] = """{"operation":"Restore"}""";
        Assert.IsFalse(CreditMetadata.Create(tags, null, null, t).Text.Song.Contains("Песня создана"));
    }

    [TestMethod]
    public void GenerationTimeFollowsHistoryThenResultThenVideoAndHonorsOverrides()
    {
        var t = Localize();
        const string video = """{"GenerationSeconds":3529.3016309}""";
        var timed = CreditMetadata.Create([], video, null, t, 3761.7074025).Text;
        StringAssert.Contains(timed.Video, "Время генерации видео\n01:02:41");
        Assert.IsFalse(timed.Video.Contains("00:58:49") || timed.Song.Contains("01:02:41"));
        StringAssert.Contains(CreditMetadata.Create([], video, null, t).Text.Video, "00:58:49");
        StringAssert.Contains(CreditMetadata.Create([], "bad json", null, t, 90061).Text.Video, "25:01:01");
        foreach (var seconds in new[] { -1d, 0, double.NaN, double.PositiveInfinity, double.MaxValue })
            Assert.IsFalse(CreditMetadata.Create([], null, null, t, seconds).Text.Video.Contains("Время генерации видео"));
        Assert.AreEqual("", timed.Apply(new(Defaults: new("")), null).Video);
        Assert.AreEqual("Вручную", timed.Apply(new(Defaults: new("Вручную")), null).Video);
        StringAssert.Contains(timed.Apply(new(), null).Video, "01:02:41");
    }

    [TestMethod]
    public async Task HistoryKeepsTheTimeOfEachFinishedClipAcrossRestarts()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new BackgroundOperationStore(files.File("operation.json"));
        var controller = new BackgroundOperationController(store);
        string project = Guid.NewGuid().ToString("N");
        string first = Guid.NewGuid().ToString("N"), second = Guid.NewGuid().ToString("N");
        var state = new BackgroundOperationState
        {
            Kind = H3MusicRunner.Kind, Title = "Клип", Project = project, Phase = BackgroundOperationPhase.Completed,
            Input = JsonSerializer.SerializeToElement(new { Id = first }), ElapsedSeconds = 3761.7,
            GenerationHistory = new(DateTimeOffset.UtcNow, "Песня", [files.File("results/" + first + ".mp4")])
        };
        store.Operation(state.Id).Save(state);
        controller.Load();
        Assert.AreEqual(3761.7, controller.SongClipGenerationSeconds(project, first));
        Assert.IsNull(controller.SongClipGenerationSeconds(Guid.NewGuid().ToString("N"), first));
        Assert.IsNull(controller.SongClipGenerationSeconds(project, second));
        await controller.RunAsync(new BackgroundOperationState
        {
            Kind = H3MusicRunner.Kind, Title = "Клип", Project = project, ElapsedSeconds = 55,
            Input = JsonSerializer.SerializeToElement(new { Id = second })
        }, _ => Task.FromResult(files.File("results/" + second + ".mp4")), () => Task.CompletedTask, default);
        var historySeconds = controller.LoadGenerationHistory().Single(h => h.Id != state.Id).ElapsedSeconds;
        Assert.IsTrue(historySeconds >= 55);
        Assert.AreEqual(historySeconds, controller.SongClipGenerationSeconds(project, second));
        var restarted = new BackgroundOperationController(store);
        restarted.Load();
        Assert.AreEqual(3761.7, restarted.SongClipGenerationSeconds(project, first));
        Assert.AreEqual(historySeconds, restarted.SongClipGenerationSeconds(project, second));

        var times = new SongClipGenerationTimes();
        times.Load([state with { Phase = BackgroundOperationPhase.Paused }, state with { Private = true },
            state with { Kind = "video.editor" }, state with { Phase = BackgroundOperationPhase.Failed }]);
        Assert.IsNull(times.Find(project, first));
        times.Remember(state with { GenerationHistory = new(null, null, [files.File($"attempts/{first}/clip.mp4")]) });
        Assert.AreEqual(3761.7, times.Find(project, first));
    }

    [TestMethod]
    public void OriginalMachineAndOverridesStayWithOneResult()
    {
        var raw = new ComputerPassport
        {
            WindowsVersion = "Microsoft Windows NT 10.0.26200.0", UserName = "SECRET", MachineName = "SECRET",
            CpuName = "Chip", RamTotalGb = 64, Gpus = [new() { Name = "GPU1", VramGb = 24 }, new() { Name = "GPU2" }]
        };
        string safe = CreditPassport.Format(raw, "Microsoft Windows 11 Pro", Localize());
        StringAssert.Contains(safe, "Windows 11");
        StringAssert.Contains(safe, "GPU1");
        StringAssert.Contains(safe, "GPU2");
        Assert.IsFalse(safe.Contains("Pro") || safe.Contains("SECRET") || safe.Contains("26200"));
        Assert.AreEqual("Windows", CreditPassport.WindowsName(raw.WindowsVersion));
        Assert.AreEqual("Windows 8.1", CreditPassport.WindowsName("Microsoft Windows 8.1 Home"));
        Assert.AreEqual("Windows 16", CreditPassport.WindowsName("Windows 16 Enterprise"));
        var options = new SongClipCredits(true, 150, "Моя правка").WithDetails("a", new("Старое видео", "", safe));
        var other = new CreditText("", "", "Новое видео", "ПК").Apply(options, "b");
        Assert.AreEqual("Новое видео", other.Video);
        Assert.AreEqual("ПК", other.Computer);
        Assert.AreEqual("Моя правка", other.Artists);
        Assert.AreEqual(safe, options.Portable().For(null).Passport);
        Assert.AreEqual("", other.Apply(options, "a").Computer);
        Assert.IsFalse(JsonSerializer.Deserialize<SongClipProject>("{}")!.HasArtwork);
    }

    [TestMethod]
    public async Task NativeWavCarriesTheActualGenerationTags()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var jobs = new MusicGenerationJobs(files.File("music"));
        var job = jobs.Create(files.Root, files.Root, "Проба", 1, 30, "rock", "[Verse]\nТолько тест");
        var tags = MusicSongMetadata.Create(job, job.Variants[0], 0);
        string file = files.File("generated.wav");
        SongClipV21Signal.WriteWav(file);
        await AudioMetadataWriter.AttachAsync(file, MusicAudioFormat.Wav, tags, [], default);
        var credits = await CreditMetadata.ReadAsync(file, null, new(), Localize(), default);
        StringAssert.Contains(credits.Text.Song, "Песня создана в\nLOPATA");
        StringAssert.Contains(credits.Text.Song, tags["LOPATA_MODEL"]);
        Assert.IsFalse(credits.Text.Song.Contains(job.Id) || credits.Text.Song.Contains("Только тест"));
        if (Environment.GetEnvironmentVariable("LOPATA_CREDIT_EVIDENCE") is { Length: > 0 } dir)
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "generated.txt"), credits.Text.Song);
            File.WriteAllText(Path.Combine(dir, "pc.txt"), CreditPassport.Capture(Localize()));
        }
    }

    [TestMethod]
    public async Task RealMp4Combinations()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_CREDIT_EVIDENCE");
        if (string.IsNullOrEmpty(root)) Assert.Inconclusive("Optional media integration test.");
        Directory.CreateDirectory(root);
        string FileAt(string file) => Path.Combine(root, file);
        var input = FileAt("original.mp4");
        var song = FileAt("test.wav");
        SongClipV21Signal.WriteWav(song);
        string stamp = new OutputProvenance { Scenario = "song-clip", Models = [new("one", "Video Test", "1.0", "video decoder")] }.Json();
        await VideoRuntime.PrepareAsync(default);
        await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:s=640x360:r=24:d=1",
            "-i", song, "-t", "1", "-c:v", "libopenh264", "-b:v", "2000000", "-c:a", "aac", "-ac", "2", "-ar", "48000",
            "-metadata", "LOPATA_VIDEO=" + stamp, "-movflags", "+use_metadata_tags", "-y", input], default);
        var original = File.ReadAllBytes(input);
        var credits = CreditPlan.Create(new("Исполнители\nСветлана", "", "Видео собрано в\nLOPATA", ""), 200);
        for (int opening = 0; opening <= 2; opening++)
        for (int end = 0; end < 2; end++)
        {
            var art = new SongClipIntro.Artwork(opening > 0, opening == 2, end == 1 ? credits : new([]));
            var output = FileAt($"test-{opening}-{end}.mp4");
            await SongClipIntro.ExportAsync(input, song, "Проверка", output, default, artwork: art);
            if (opening == 0 && end == 0) CollectionAssert.AreEqual(original, File.ReadAllBytes(output));
            using var probe = await VideoRuntime.ProbeAsync(output, default);
            var expected = 1 + (opening > 0 ? 125 / 24d : 0) + (opening == 2 ? 4 : 0) + art.Credits.Seconds;
            var duration = probe.RootElement.GetProperty("format").GetProperty("duration").GetString()!;
            Assert.AreEqual(expected, double.Parse(duration, CultureInfo.InvariantCulture), .065);
            Assert.AreEqual(stamp, AudioConversionMetadata.ProbeTags(probe.RootElement)["LOPATA_VIDEO"]);
        }
        async Task VerifyPart(SongClipIntro.Preview preview, string name, int frames, int width)
        {
            using var probe = await VideoRuntime.ProbeAsync(preview.File, default);
            var streams = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            Assert.IsTrue(streams.Any(s => s.GetProperty("codec_type").GetString() == "audio"));
            var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
            Assert.AreEqual(frames.ToString(CultureInfo.InvariantCulture), video.GetProperty("nb_frames").GetString());
            Assert.AreEqual(width, video.GetProperty("width").GetInt32());
            Assert.IsFalse(AudioConversionMetadata.ProbeTags(probe.RootElement).ContainsKey("LOPATA_VIDEO"));
            File.Copy(preview.File, FileAt(name), true);
        }
        using var prefix = await SongClipIntro.PreviewPartAsync(new(true, true, new([])), song, "Проверка", 640, 360, default, input);
        await VerifyPart(prefix, "preview-opening.mp4", 221, 640);
        using var suffix = await SongClipIntro.PreviewPartAsync(new(false, false, credits), "", "", 640, 360, default, input);
        await VerifyPart(suffix, "preview-ending.mp4", credits.Frames, 640);
        using var blank = await SongClipIntro.PreviewPartAsync(new(false, false, credits), "", "", 960, 540, default);
        await VerifyPart(blank, "preview-no-clip.mp4", credits.Frames, 960);
        string large = FileAt("wide.mp4");
        await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-f", "lavfi", "-i", "color=c=blue:s=1280x720:r=30:d=1",
            "-i", song, "-t", "1", "-c:v", "libopenh264", "-b:v", "3000000", "-c:a", "aac", "-ac", "2",
            "-metadata", "LOPATA_VIDEO=" + stamp, "-movflags", "+use_metadata_tags", "-y", large], default);
        using var smaller = await SongClipIntro.PreviewPartAsync(new(false, false, credits), "", "", 1280, 720, default, large);
        await VerifyPart(smaller, "preview-scaled.mp4", (int)Math.Ceiling(credits.Frames * 30d / 24), 960);
        var edited = CreditPlan.Create(new("Исполнители\nТатьяна", "", "Видео собрано в\nLOPATA", ""), 100);
        await SongClipIntro.ExportAsync(input, song, "Проверка", FileAt("edited.mp4"), default,
            artwork: new(false, true, edited));
        CollectionAssert.AreEqual(original, File.ReadAllBytes(input));
    }
}
