using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using NAudio.Wave;

namespace AIHub.Tests;

[TestClass]
public sealed class QwenSongTimingTests
{
    private static ExternalSongRequest Song(string lyrics) => new("山.mp3", new string('A', 64), lyrics);
    private static string Json(params (int Index, string Text, double Start, double End)[] entries) =>
        JsonSerializer.Serialize(new { schema = 1, status = "ok", entries = entries.Select(e =>
            new { index = e.Index, text = e.Text, start = e.Start, end = e.End }) });

    [TestMethod]
    public void MandarinRoutesByTextOrExplicitAudioChoiceOnly()
    {
        Assert.IsTrue(Song("月光如水").UsesQwen);
        Assert.IsFalse(Song("Песня о реке").UsesQwen);
        Assert.IsFalse(Song("明日の光").UsesQwen);
        Assert.IsFalse(Song("꿈의 山").UsesQwen);
        var original = Song("");
        var selected = original with { ChineseAudio = true };
        Assert.IsFalse(original.UsesQwen);
        Assert.IsTrue(selected.UsesQwen);
        Assert.AreNotEqual(original.Id, selected.Id);
        Assert.AreEqual(selected.Id, JsonSerializer.Deserialize<ExternalSongRequest>(JsonSerializer.Serialize(selected))!.Id);
    }

    [TestMethod]
    public void OptionalDownloadsSeparateAlignmentFromTranscription()
    {
        var align = QwenSongComponents.Required(false).Select(e => e.Id).ToHashSet();
        Assert.Contains(QwenSongComponents.Aligner, align);
        Assert.IsFalse(align.Any(id => id.StartsWith(QwenSongComponents.Asr, StringComparison.Ordinal)));
        Assert.IsTrue(QwenSongComponents.Required(true).Any(e => e.Id == QwenSongComponents.Asr));
        Assert.IsFalse(MusicLyricsAlignmentService.RequiredComponents.Intersect(QwenSongComponents.Entries.Select(e => e.Id)).Any());
        Assert.IsTrue(QwenSongComponents.Entries.All(e => e.DownloadSizeBytes > 0 && e.Sha256?.Length == 64 &&
            ComponentSemanticPassportCatalog.HasPassport(e.Id) && e.LicenseIds.Count == 1));
        Assert.AreEqual(QwenSongComponents.Entries.Count, QwenSongComponents.Entries.Select(e => e.FileName).Distinct().Count());
    }

    [TestMethod]
    public async Task DecliningOptionalDownloadPrecedesAnyInstallOrStateWrite()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var statePath = Path.Combine(files.Root, "empty.json");
        var manager = new ComponentManager(new ComponentStateStore(statePath));
        long offered = 0;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Task Refuse(long size, CancellationToken token)
        {
            offered = size;
            return Task.FromCanceled(cancelled.Token);
        }
        await Assert.ThrowsAsync<OperationCanceledException>(() => QwenSongComponents.PrepareAsync(manager, false, Refuse, default));
        var alignmentBytes = offered;
        Assert.IsGreaterThan(1_800_000_000L, alignmentBytes);
        await Assert.ThrowsAsync<OperationCanceledException>(() => QwenSongComponents.PrepareAsync(manager, true, Refuse, default));
        Assert.IsGreaterThan(4_000_000_000L, offered - alignmentBytes);
        Assert.IsFalse(File.Exists(statePath));
    }

    [TestMethod]
    public void RejectsSilenceAndIsolatedClicksBeforePython()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var path = Path.Combine(files.Root, "quiet.wav");
        foreach (var active in new[] { 0, 1, 5 })
        {
            using (var audio = new WaveFileWriter(path, new WaveFormat(16000, 16, 1)))
            {
                var samples = new short[16000];
                Array.Fill(samples, (short)2);
                for (var i = 0; i < active * 640; i++) samples[6400 + i] = (short)(500 * Math.Sin(i * .05));
                audio.WriteSamples(samples, 0, samples.Length);
            }
            Assert.AreEqual(active >= 5, QwenSongTiming.HasSignal(path, default));
        }
    }

    [TestMethod]
    public async Task RepeatedLinesAndPartialCoverageKeepFullTextAndOnlyMeasuredLrc()
    {
        const string lyrics = "[Verse]\n  月光如水\n\n山川\n月光如水";
        var request = Song(lyrics);
        var result = QwenSongTiming.Read(Json((0,"月光如水",.05,.4), (2,"月光如水",.7,.95)), lyrics, 1);
        Assert.AreEqual("partial", result.State);
        Assert.AreEqual(lyrics.LastIndexOf('月'), result.Lines[1].SourceStart);
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var raw = Path.Combine(files.Root, "base.wav");
        var copy = Path.Combine(files.Root, "中文.wav");
        MusicOutputTests.WriteWave(raw);
        var timing = ExternalSongPreparation.CreateTiming(request, result,
            await MusicLyricsTimingMetadata.AudioPayloadHashAsync(raw, default));
        timing.Validate();
        Assert.IsTrue(QwenSongTiming.CanReuse(timing, request));
        Assert.IsFalse(QwenSongTiming.CanReuse(timing with { Provider = ChineseSongTiming.Provider }, request));
        await MusicLyricsTimingMetadata.WriteCopyAsync(raw, copy, timing, default);
        using var probe = JsonDocument.Parse("{}");
        var imported = await SongClipSourceMetadata.ReadAsync(copy, probe.RootElement, default);
        Assert.AreEqual(lyrics, imported.Lyrics);
        Assert.AreEqual("[re:LOPATA]\n[00:00.05]月光如水\n[00:00.70]月光如水\n", imported.Timings);
    }

    [TestMethod]
    public void SpeechWithoutTextIsAnAdditionAndNeverBorrowsSourceOffsets()
    {
        var result = QwenSongTiming.Read(Json((-1,"星星",.6,1), (-1,"月亮",2,3)), "", 4);
        var timing = ExternalSongPreparation.CreateTiming(Song("") with { ChineseAudio = true }, result, new string('B',64));
        timing.Validate();
        Assert.AreEqual("星星\n月亮", timing.SourceLyrics);
        Assert.AreEqual(3, timing.Lines[1].SourceStart);
        Assert.IsTrue(timing.Performance!.Entries.All(l => l.Kind == MusicPerformedLine.Addition));
    }

    [TestMethod]
    public void RefusalCannotContainOrCreateTimestamps()
    {
        foreach (var status in new[] { "unreliable", "silence", "too_long", "not_chinese" })
        {
            var result = QwenSongTiming.Read(JsonSerializer.Serialize(new {schema=1,status,entries=Array.Empty<object>()}),"月亮",6);
            Assert.AreEqual("unavailable", result.State);
            Assert.IsNotNull(QwenSongTiming.Notice(result));
            var timing = ExternalSongPreparation.CreateTiming(Song("月亮"), result, new string('C',64));
            timing.Validate();
            Assert.IsFalse(timing.HasPlaybackTiming);
            Assert.AreEqual("月亮", timing.SourceLyrics);
            var forged = Json((0,"月亮",1,2)).Replace("\"ok\"", "\"" + status + "\"");
            Assert.ThrowsExactly<InvalidDataException>(() => QwenSongTiming.Read(forged, "月亮", 6));
        }
    }

    [TestMethod]
    public void CorruptOrUnrelatedRepliesAreNotImported()
    {
        foreach (var value in new[] { "{}", Json(), Json((0,"水",1,2)), Json((0,"月",1,1)),
            Json((0,"月",-1,1)), Json((1,"山",0,10)), Json((2,"山",1,2)),
            Json((0,"月",1,3),(1,"山",2,4)), Json((0,"月",1,2),(0,"月",2,3)),
            Json((1,"山",1,2),(0,"月",2,3)), Json((0,"月",1,2)).Replace("\"index\":0,", "") })
            Assert.ThrowsExactly<InvalidDataException>(() => QwenSongTiming.Read(value,"月\n山",6));
    }
}
