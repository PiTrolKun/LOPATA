using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class MusicLyricsPerformanceTests
{
    [TestMethod]
    public void RecognizedOrderKeepsRepeatedPhrasesAndSeparatesUncertainWords()
    {
        const string lyrics = "Снова дождь\nFollow the light\nПропущенная строка";
        var extra = new[] { Word("Эй", 10, 10.3), Word("друзья", 10.4, 11) };
        var raw = new[] { Word("Follow", 1, 1.3), Word("the", 1.4, 1.5), Word("light", 1.6, 2),
            Word("снова", 4, 4.3), Word("дождь", 4.4, 5), Word("снова", 7, 7.4), Word("дождь", 7.5, 8),
            extra[0], extra[1], Word("сомнительно", 13, 13) };
        var json = JsonSerializer.Serialize(new
        {
            schema = 2, provider = MusicLyricsAlignmentService.Provider, version = MusicLyricsAlignmentService.ProviderVersion,
            source_hash = MusicTimedLyrics.HashLyrics(lyrics), duration_seconds = 17d, heads = new { raw, e2e = extra }
        });

        var result = MusicLyricsRnnProtocol.Read(json, lyrics, 17);
        var entries = result.Performance!.Entries;
        CollectionAssert.AreEqual(new[] { "Follow the light", "снова дождь", "снова дождь", "Эй друзья", "сомнительно" },
            entries.Select(entry => entry.Text).ToArray());
        CollectionAssert.AreEqual(new[] { MusicPerformedLine.Matched, MusicPerformedLine.Matched, MusicPerformedLine.Addition,
            MusicPerformedLine.Addition, MusicPerformedLine.Candidate }, entries.Select(entry => entry.Kind).ToArray());
        Assert.AreEqual("partial", result.State);
        Assert.IsNull(entries[^1].EndSeconds);
        Assert.HasCount(1, result.Lines);
    }

    [TestMethod]
    public void TimingAloneDoesNotConfirmUncorroboratedPhrases()
    {
        const string lyrics = "Ло-па-та! Ло-па-та!\nИсходная строка";
        var raw = new[] { Word("лопота", 1, 2), Word("лопа", 2.1, 2.8), Word("слово", 5, 5.5),
            Word("а", 7, 7.2), Word("а", 7.3, 7.5), Word("только", 10, 10.2), Word("начало", 10.3, 10.3) };
        var json = JsonSerializer.Serialize(new
        {
            schema = 2, provider = MusicLyricsAlignmentService.Provider, version = MusicLyricsAlignmentService.ProviderVersion,
            source_hash = MusicTimedLyrics.HashLyrics(lyrics), duration_seconds = 17d,
            heads = new { raw, e2e = new[] { Word("Лобата", 1, 2), Word("лопата", 2.1, 2.8),
                Word("только", 10, 10.2), Word("мнимый", 13, 13.4), Word("текст", 13.5, 14) } }
        });

        var result = MusicLyricsRnnProtocol.Read(json, lyrics, 17);
        var entries = result.Performance!.Entries;
        Assert.AreEqual("", result.Performance.Text());
        Assert.AreEqual(MusicPerformedLine.Candidate, entries[0].Kind);
        Assert.AreEqual(1d, entries[0].StartSeconds);
        Assert.AreEqual(2.8d, entries[0].EndSeconds);
        Assert.IsTrue(entries.Skip(1).All(entry => entry.Kind == MusicPerformedLine.Candidate));
        CollectionAssert.AreEqual(new[] { "слово", "а а", "только начало", "мнимый текст" },
            entries.Skip(1).Select(entry => entry.Text).ToArray());
        Assert.IsEmpty(result.Lines);
    }

    [TestMethod]
    public void SeparatePassesCannotConfirmOnePhraseByContributingDifferentWords()
    {
        var raw = new[] { new MusicPerformedWord("Пятый", 1, 1.4), new MusicPerformedWord("маршрут", 1.5, 2) };
        var result = MusicLyricsPerformanceMatcher.Match("Авторская строка", 10, raw, [[raw[0]], [raw[1]]]);
        Assert.AreEqual(MusicPerformedLine.Candidate, result.Performance!.Entries.Single().Kind);
    }

    [TestMethod]
    public async Task ExportCopyBindsConfirmedPerformanceToOneAudioAndPreservesAuthorText()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var original = Path.Combine(files.Root, "original.wav");
        var copy = Path.Combine(files.Root, "copy.wav");
        var source = "Другая строка\nМой текст";
        Wave(original);
        var originalBytes = File.ReadAllBytes(original);
        var timing = new MusicTimedLyrics
        {
            JobId = new string('a', 32), Variant = 0, SourceLyrics = source, LyricsHash = MusicTimedLyrics.HashLyrics(source),
            AudioPayloadHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(original, CancellationToken.None),
            DurationSeconds = 5, Provider = MusicLyricsAlignmentService.Provider, ProviderVersion = MusicLyricsAlignmentService.ProviderVersion,
            Performance = new([new("Мой текст", .5, 1, MusicPerformedLine.Matched), new("Эй", 1.5, 2, MusicPerformedLine.Addition),
                new("[стон]", 2.5, 3, MusicPerformedLine.VocalEvent), new("сомнительно", 3.5, null, MusicPerformedLine.Candidate)])
        };

        await MusicLyricsTimingMetadata.WriteCopyAsync(original, copy, timing, CancellationToken.None);
        var roundTrip = await MusicLyricsTimingMetadata.ReadVerifiedAsync(copy, CancellationToken.None);
        Assert.IsNotNull(roundTrip);
        Assert.AreEqual(source, roundTrip.SourceLyrics);
        Assert.AreEqual("Мой текст\nЭй\n[стон]", roundTrip.PerformedText());
        Assert.HasCount(3, roundTrip.Performance!.Entries);
        CollectionAssert.AreEqual(originalBytes, File.ReadAllBytes(original));
        using var probe = JsonDocument.Parse("{}");
        Assert.AreEqual(roundTrip.PerformedText(), (await SongClipSourceMetadata.ReadAsync(copy, probe.RootElement, CancellationToken.None)).Lyrics);

        var wrongAudio = File.ReadAllBytes(copy);
        wrongAudio[44] ^= 1;
        File.WriteAllBytes(copy, wrongAudio);
        await Assert.ThrowsAsync<InvalidDataException>(() => MusicLyricsTimingMetadata.ReadVerifiedAsync(copy, CancellationToken.None));
    }

    [TestMethod]
    public void ClipUsesKnownBoundariesAndNeverUsesAnEventAsWords()
    {
        var rows = new MusicPerformedLine[]
        {
            new("first second", 1, 4, MusicPerformedLine.Matched)
            { Words = [new("first", 1, 2), new("second", 3, 4)] },
            new("[вздох]", 4.5, 5, MusicPerformedLine.VocalEvent),
            new("known start", 7, null, MusicPerformedLine.Addition),
            new("candidate", 8, 9, MusicPerformedLine.Candidate)
        };
        var slice = ShortsJob.SliceConfirmed(rows, 2.5, 6);
        CollectionAssert.AreEqual(new[] { "second", "[вздох]", "known start" }, slice.Select(row => row.Text).ToArray());
        Assert.AreEqual(.5, slice[0].Words[0].StartSeconds);
        Assert.AreEqual(1.5, slice[0].EndSeconds);
        Assert.IsNull(slice[2].EndSeconds);
        var attempt = new SongClipAttempt("", "", "", "", "", "", "", new(), "", 1)
        { TimingVersion = 1, ConfirmedTiming = slice };
        var words = JsonSerializer.SerializeToElement(GlitchframeRunner.WordsForAttempt(attempt));
        Assert.AreEqual(1, words.GetArrayLength());
        Assert.AreEqual("second", words[0].GetProperty("word").GetString());
        Assert.AreEqual(.5, words[0].GetProperty("t_start").GetDouble());
        Assert.AreEqual(1.5, words[0].GetProperty("t_end").GetDouble());
        Assert.IsTrue(SongClipVisualProtocol.Source(attempt).Timings[1].IsVocalEvent);
        var partial = attempt with { ConfirmedTiming = [new("one two", 1, null, MusicPerformedLine.Matched)
            { Words = [new("one", 1, 2), new("two", 2, null)] }] };
        var bounded = JsonSerializer.SerializeToElement(GlitchframeRunner.WordsForAttempt(partial));
        Assert.AreEqual(1, bounded.GetArrayLength());
        Assert.AreEqual("one", bounded[0].GetProperty("word").GetString());
    }

    [TestMethod]
    public void ConfirmedClipSnapshotCanResumeAndRejectsChangedWords()
    {
        using var files = new MusicProjectTests.Files();
        var store = new SongClipStore(files.Root);
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"),
            "song.wav", "", "test", "word", "", new(), "", 1)
        {
            TimingVersion = 1, ConfirmedTiming = [new("word", 0, 1, MusicPerformedLine.Matched) { Words = [new("word", 0, 1)] }]
        };
        store.EnsureAttemptSnapshot(attempt);
        store.EnsureAttemptSnapshot(attempt);
        Assert.Throws<InvalidDataException>(() => store.EnsureAttemptSnapshot(attempt with
        {
            ConfirmedTiming = [attempt.ConfirmedTiming[0] with { Words = [new("word", 0, .8)] }]
        }));
    }

    private static object Word(string text, double start, double end) => new { text, start, end };

    private static void Wave(string path)
    {
        using var writer = new BinaryWriter(File.Create(path));
        const int bytes = 16_000 * 5 * 2;
        writer.Write("RIFF"u8); writer.Write(36 + bytes); writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(16_000); writer.Write(32_000);
        writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(bytes); writer.Write(new byte[bytes]);
    }
}
