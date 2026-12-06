using System.IO;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class VideoFailureReportTests
{
    [TestMethod]
    [DataRow("song.clip.h3_music_context")]
    [DataRow("video.shorts")]
    [DataRow("video.vace13.generate")]
    [DataRow("video.preparation.export")]
    [DataRow("video.editor")]
    [DataRow("video-upscale")]
    [DataRow("video-upscale-partial")]
    [DataRow("music.video")]
    [DataRow("video-converter")]
    public async Task WritesOneReportWithOnlyTheCurrentVideoOperation(string kind)
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var desktop = fixture.File("desktop");
        using (var report = VideoFailureReport.Enter(kind, "operation-1", desktop)!)
        {
            report.MarkStarted();
            await Task.Run(() => {
                _ = VideoGenerationWorkerCrashException.FromExit(17, "ffmpeg stderr: first error");
                VideoFailureReport.Record("fake token=none api_key=synthetic-secret");
            });
            await report.SaveAsync(new IOException("final failure"));
        }

        using (var report = VideoFailureReport.Enter(kind, "operation-2", desktop)!)
        {
            report.MarkStarted();
            await report.SaveAsync(new OperationCanceledException());
            await report.SaveAsync(new BackgroundOperationWaitingException("paused"));
            await report.SaveAsync();
        }
        var log = await File.ReadAllTextAsync(Directory.GetFiles(desktop).Single());
        StringAssert.Contains(log, "operation-1");
        StringAssert.Contains(log, "exit=0x00000011");
        StringAssert.Contains(log, "ffmpeg stderr: first error");
        StringAssert.Contains(log, "final failure");
        Assert.DoesNotContain("synthetic-secret", log);
        Assert.DoesNotContain("operation-2", log);
        Assert.IsNull(VideoFailureReport.Enter("music.generate", "operation-3", desktop));
    }

    [TestMethod]
    public async Task HandledConversionErrorsStillProduceADesktopReport()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var desktop = fixture.File("desktop");
        using var report = VideoFailureReport.Enter("video-converter", "conversion", desktop)!;
        report.MarkStarted();
        VideoFailureReport.RecordHandled("Conversion item 2", new IOException("invalid frames"));
        await report.SaveAsync();
        var log = await File.ReadAllTextAsync(Directory.GetFiles(desktop).Single());
        StringAssert.Contains(log, "Conversion item 2");
        StringAssert.Contains(log, "invalid frames");
    }

    [TestMethod]
    public async Task ExhaustedWorkerRetriesAreReportedEvenWhenTheJobCanResume()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var desktop = fixture.File("desktop");
        using var report = VideoFailureReport.Enter("video.h3.generate", "operation-4", desktop)!;
        report.MarkStarted();
        VideoFailureReport.Record("Worker failure after retry");
        await report.SaveAsync(new BackgroundOperationWaitingException("VideoPrep.H3RetriesExhausted"));
        var log = await File.ReadAllTextAsync(Directory.GetFiles(desktop).Single());
        StringAssert.Contains(log, "Worker failure after retry");
        StringAssert.Contains(log, "VideoPrep.H3RetriesExhausted");
    }
}
