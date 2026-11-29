using System.IO;
using System.Security.Cryptography;
using AIHub.Controls.VideoEditor;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ExternalSongPreparationTests
{
    [TestMethod]
    public void TranscribedLyricsKeepMeasuredIntervalsAndExcludeUnconfirmedWords()
    {
        var request = new ExternalSongRequest("recording.m4a", new string('A', 64), "");
        var result = new MusicLyricsAlignmentResult(10, "fixture", "1", "partial", [], "")
        {
            Performance = new([
                new("первая строка", .5, 1.75, MusicPerformedLine.Addition),
                new("шум", 2, 3, MusicPerformedLine.Candidate),
                new("вторая строка", 4, null, MusicPerformedLine.Addition),
                new("третий припев", 5, 6, MusicPerformedLine.Addition)])
        };
        var timing = ExternalSongPreparation.CreateTiming(request, result, new string('C', 64));
        timing.Validate();
        Assert.AreEqual("первая строка\nвторая строка\nтретий припев", timing.SourceLyrics);
        Assert.HasCount(2, timing.Lines);
        Assert.AreEqual(5, timing.Lines[1].StartSeconds);
        Assert.AreEqual("третий припев", timing.SourceLyrics.Substring(timing.Lines[1].SourceStart, timing.Lines[1].SourceLength));
        Assert.IsNull(timing.Performance!.Entries[2].EndSeconds);
        var subtitles = VideoEditorWindow.CreateSongSubtitles(timing.Performance.Entries, at: 12, duration: 10, "song", "Recording");
        CollectionAssert.AreEqual(new[] { "первая строка", "третий припев" }, subtitles.Select(line => line.Text).ToArray());
        Assert.AreEqual(12.5, subtitles[0].Start);
        Assert.AreEqual(18d, subtitles[1].End);
    }

    [TestMethod]
    public async Task EmbeddedPerformanceIsReusedWithoutChangingAudioOrProjectSource()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        using var storage = ManagedWorkStorage.Use(new(files.Root, () => new()));
        var raw = Path.Combine(files.Root, "base.wav");
        var source = Path.Combine(files.Root, "external.wav");
        MusicOutputTests.WriteWave(raw);
        var payload = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(raw, default);
        var request = new ExternalSongRequest(source, new string('A', 64), "Подсказка автора");
        var alignment = new MusicLyricsAlignmentResult(1, "fixture", "1", "partial", [], "")
        { Performance = new([new("действительно спето", .2, .7, MusicPerformedLine.Addition)]) };
        var timing = ExternalSongPreparation.CreateTiming(request, alignment, payload);
        await MusicLyricsTimingMetadata.WriteCopyAsync(raw, source, timing, default);
        var original = await File.ReadAllBytesAsync(source);
        var fromFile = await ExternalSongPreparation.SuggestedLyricsAsync(source, default);
        Assert.AreEqual(request.Lyrics, fromFile);
        var selected = await ExternalSongPreparation.RequestAsync(source, fromFile, default);
        var prepared = await ExternalSongPreparation.RunAsync(selected, "fixture", null, default);
        Assert.AreNotEqual(source, prepared.Path);
        Assert.AreEqual(payload, prepared.Timing.AudioPayloadHash);
        Assert.AreEqual("действительно спето", prepared.Timing.PerformedText());
        Assert.AreEqual(prepared.Path, (await ExternalSongPreparation.RunAsync(selected, "fixture", null, default)).Path);
        var cancelled = new CancellationToken(true);
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await ExternalSongPreparation.RunAsync(selected, "fixture", null, cancelled));
        CollectionAssert.AreEqual(original, await File.ReadAllBytesAsync(source));
        var changedHint = await ExternalSongPreparation.RequestAsync(source, "Другая подсказка", default);
        Assert.AreNotEqual(selected.Id, changedHint.Id);
    }

    [TestMethod, TestCategory("Native")]
    public async Task LocalRecordingCanBePreparedWithAndWithoutLyrics()
    {
        var source = Environment.GetEnvironmentVariable("LOPATA_EXTERNAL_SONG_TEST");
        if (string.IsNullOrWhiteSpace(source)) Assert.Inconclusive("Opt in with a local audio file.");
        var manager = new ComponentManager();
        if (!MusicLyricsComponentCatalog.IsAvailable(manager)) Assert.Inconclusive("Use the installed Multilingual v2 bundle.");
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        using var storage = ManagedWorkStorage.Use(new(files.Root, () => new()));
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"), enabled: true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        var token = deadline.Token;
        await MusicLyricsComponentCatalog.VerifyAsync(manager, token);
        var inputBytes = SHA256.HashData(await File.ReadAllBytesAsync(source, token));
        var blank = await ExternalSongPreparation.RequestAsync(source, "", token);
        var recognition = await ExternalSongPreparation.RunAsync(blank, "fixture", null, token);
        var actual = SongClipSourceMetadata.ConfirmedLines(recognition.Timing).Where(line => line.IsSpoken).ToArray();
        Assert.IsGreaterThan(0, actual.Length);
        Assert.IsTrue(actual.Any(line => line.StartSeconds is not null && line.EndSeconds is not null));
        var hint = string.Join('\n', actual.Take(3).Select(line => line.Text));
        var supplied = await ExternalSongPreparation.RequestAsync(source, hint, token);
        var aligned = await ExternalSongPreparation.RunAsync(supplied, "fixture", null, token);
        Assert.AreEqual(hint, aligned.Timing.SourceLyrics);
        Assert.IsNotEmpty(aligned.Timing.Lines);
        Assert.AreNotEqual(recognition.Path, aligned.Path);
        Assert.AreEqual(aligned.Path, (await ExternalSongPreparation.RunAsync(supplied, "fixture", null, token)).Path);
        CollectionAssert.AreEqual(inputBytes, SHA256.HashData(await File.ReadAllBytesAsync(source, token)));
    }
}
