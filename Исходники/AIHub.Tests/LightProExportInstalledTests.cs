using System.Globalization;
using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class LightProExportInstalledTests
{
    public TestContext TestContext { get; set; } = null!;

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task ReopenRenderedLightProAndExportWithOpeningAndCredits()
    {
        if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_EXPORT") is not { Length: > 0 } directory)
        {
            Assert.Inconclusive("Set AIHUB_LIGHTPRO_EXPORT to the finished LightProInstalledTests run directory.");
            return;
        }
        Assert.IsTrue(Path.IsPathFullyQualified(directory));
        var token = TestContext.CancellationToken;
        var store = new SongClipStore(Path.Combine(directory, "projects"));
        var project = store.List(includeHidden: true).Single();
        Assert.AreEqual("Ключ у маяка", project.Name);
        Assert.AreEqual("", project.PendingAttemptId, "Wait until the H3 run saves its result.");
        var result = project.Results.Single();
        Assert.IsTrue(result.LightPro);
        Assert.AreEqual(SongClipRunMode.LightPro, result.RunMode);
        Assert.IsTrue(project.IntroEnabled && project.Credits?.Enabled == true);
        var song = store.Resolve(project.Id, project.Song);
        var input = store.Resolve(project.Id, result.File);
        var root = Directory.CreateDirectory(Path.Combine(directory, "export")).FullName;
        var output = Path.Combine(root, "lightPRO-4K.mp4");
        Assert.IsTrue(store.CanExportTo(project.Id, output));
        using var audit = ComponentAudit.UseTestStore(ComponentAudit.StoreDirectory, enabled: false);
        using var operation = ComponentAudit.CaptureOperation();
        var language = new LocalizationService();
        language.Load("ru");
        await using var read = File.OpenRead(input);
        var originalHash = await H3MontageBinding.HashAsync(input, token);
        // The installed runner saves the clean MP4 directly. Recreate the UI's per-result
        // computer card in memory, without updating project.json or recording a project export.
        var options = project.Credits!;
        var detail = options.For(result.Id);
        if (detail.Passport is null)
            options = options.WithDetails(result.Id, detail with { Passport = CreditPassport.Capture(language.T) });
        var metadata = await CreditMetadata.ReadAsync(song, input, options.For(result.Id), language.T, token,
            videoGenerationSeconds: result.GenerationSeconds, runMode: SongClipRunMode.From(result));
        var text = metadata.Text.Apply(options, result.Id);
        Assert.IsTrue(text.RequiredMode);
        StringAssert.Contains(text.Video, "lightPRO");
        var credits = CreditPlan.Create(text, options.SpeedPercent);
        var mode = credits.Cards.Single(c => c.Kicker == language.T("SongClip.Credits.Mode"));
        StringAssert.Contains(mode.Title, "lightPRO");
        StringAssert.Contains(mode.Title + mode.Lower + mode.Note, language.T("SongClip.Ultra.DetailPlus"));
        var artwork = new SongClipIntro.Artwork(project.IntroEnabled, project.IntroAge18, credits);
        var progress = new ExportLog(Path.Combine(root, "progress.log"));
        using var source = await VideoRuntime.ProbeAsync(input, token);
        var seconds = double.Parse(source.RootElement.GetProperty("format").GetProperty("duration").GetString()!,
            CultureInfo.InvariantCulture);
        const int fps = 24;
        var intro = (int)Math.Ceiling(SongClipV21Signal.DurationSeconds * fps) + 2 * fps + (artwork.Age18 ? 4 * fps : 0);
        var main = (int)Math.Ceiling(seconds * fps - .0001);
        var expected = intro + main + credits.Frames;
        progress.Write($"Opening {intro}, video {main}, credits {credits.Frames}, total {expected} frames.");
        await SongClipIntro.ExportAsync(input, song, project.Name, output, token, progress, artwork);
        using var exported = await VideoRuntime.ProbeAsync(output, token);
        var streams = exported.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
        Assert.IsTrue(streams.Any(s => s.GetProperty("codec_type").GetString() == "audio"));
        Assert.AreEqual(3840, video.GetProperty("width").GetInt32());
        Assert.AreEqual(2160, video.GetProperty("height").GetInt32());
        Assert.AreEqual("24/1", video.GetProperty("avg_frame_rate").GetString());
        var actual = int.Parse(video.GetProperty("nb_frames").GetString()!, CultureInfo.InvariantCulture);
        Assert.IsTrue(Math.Abs(expected - actual) <= 1, $"Expected {expected} frames, found {actual}.");
        var tags = AudioConversionMetadata.ProbeTags(exported.RootElement);
        Assert.AreEqual(AudioConversionMetadata.ProbeTags(source.RootElement)["LOPATA_VIDEO"], tags["LOPATA_VIDEO"]);
        Assert.AreEqual("song-clip/intro-export", JsonSerializer.Deserialize<OutputProvenance>(tags["LOPATA_INTRO"])?.Scenario);
        Assert.AreEqual(result.RunMode, H3MusicResultValidation.Provenance(exported.RootElement)?.SongClipMode);
        Assert.AreEqual(originalHash, await H3MontageBinding.HashAsync(input, token));
        await Frame("opening", intro - 3 * fps);
        await Frame("title", intro - fps);
        await Frame("video", intro + main / 2);
        await Frame("mode", intro + main + credits.Cards.TakeWhile(c => c != mode).Sum(c => c.Interval)
            + mode.Build + mode.Hold / 2);
        progress.Write($"Verified {actual} frames · {output}");

        async Task Frame(string name, int frame)
        {
            var path = Path.Combine(root, name + ".png");
            var at = (frame / (double)fps).ToString("F6", CultureInfo.InvariantCulture);
            await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-ss", at, "-i", output,
                "-frames:v", "1", "-vf", "scale=960:-2", "-y", path], token);
            if (new FileInfo(path).Length == 0) throw new InvalidDataException(path);
        }
    }

    private sealed class ExportLog(string file) : IProgress<SongClipIntro.ExportProgress>
    {
        private readonly object _gate = new();
        internal void Write(string line)
        {
            lock (_gate) File.AppendAllText(file, $"{DateTimeOffset.Now:O} {line}{Environment.NewLine}");
        }
        public void Report(SongClipIntro.ExportProgress value) => Write($"{value.Stage} {value.Fraction:P0}");
    }
}
