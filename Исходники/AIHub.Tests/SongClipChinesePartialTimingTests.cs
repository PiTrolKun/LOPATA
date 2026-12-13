using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipChinesePartialTimingTests
{
    private static MusicTimedLyrics Timing(string lyrics)
    {
        const string heard = """
            {"result":{"language":"zh"},"transcription":[
                {"text":"风吹过山谷","offsets":{"from":5123,"to":7543}},
                {"text":"月光如水","offsets":{"from":10000,"to":12000}}]}
            """;
        var result = ChineseSongTiming.Read(heard, lyrics, 15, default);
        var timing = ExternalSongPreparation.CreateTiming(new("song.wav", new string('A', 64), lyrics),
            result, new string('B', 64));
        timing.Validate();
        return timing;
    }

    private static SongClipAttempt Imported(MusicTimedLyrics timing) => new(
        Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), "song.wav", "", "战歌",
        timing.SourceLyrics.Replace("\n", "\r\n"), MusicLyricsTimingMetadata.Lrc(timing), new(), "", 1);

    [TestMethod]
    public void MissingVersesKeepAllSourceLinesAndExactIntervalsAcrossResume()
    {
        var timing = Timing("天色渐暗\n[Chorus]\n风吹过山谷\n\n繁星闪烁\n月光如水\n繁星闪烁");
        var attempt = Imported(timing).WithVerifiedTiming(timing);
        Assert.IsTrue(attempt.PartialLyricTiming);
        Assert.AreEqual(timing.AudioPayloadHash, attempt.ConfirmedAudioHash);
        Assert.HasCount(2, attempt.ConfirmedTiming!);
        var restored = JsonSerializer.Deserialize<SongClipAttempt>(JsonSerializer.Serialize(attempt))!;
        var source = SongClipVisualProtocol.Source(restored);
        Assert.IsTrue(source.PartialLyricTiming);
        CollectionAssert.AreEqual(new[] { "天色渐暗", "风吹过山谷", "繁星闪烁", "月光如水", "繁星闪烁" }, source.Lines);
        Assert.HasCount(2, source.Timings);
        Assert.AreEqual(5.123, source.Timings[0].StartSeconds);
        Assert.AreEqual(7.543, source.Timings[0].EndSeconds!.Value);
        Assert.IsEmpty(SongClipMontageProtocol.Anchors(source, new(1, 0, 5)));
        Assert.AreEqual("风吹过山谷", SongClipSceneTiming.Lines(source, new(2, 6, 8)).Single());
        foreach (var slot in new SongClipMontageSlot[] { new(1, 0, 5), new(3, 8, 10), new(5, 12, 15) })
        {
            Assert.IsFalse(SongClipVocalDirection.For(source, slot).Instrumental);
            var shot = new SongClipMontageShot(slot.Index, slot.StartSeconds, slot.DurationSeconds,
                "The singer sings directly to camera.", [], "fresh", true, [], "medium", "eye_level");
            Assert.AreSame(shot, SongClipVocalDirection.ForRender(source, shot));
        }
        var mixed = SongClipVocalDirection.For(source, new(1, 5, 9)).Instruction;
        Assert.Contains("0.123-2.543s", mixed);
        Assert.DoesNotContain("closed", mixed);
        Assert.Contains("Vocal throughout", SongClipVocalDirection.For(source, new(2, 6, 7)).Instruction);
    }

    [TestMethod]
    public void CompleteLyricsRetainOldContractAndEditsInvalidateConfirmation()
    {
        var timing = Timing("[Verse]\n  风吹过山谷\n\n月光如水");
        var input = Imported(timing);
        var attempt = input.WithVerifiedTiming(timing);
        Assert.HasCount(2, attempt.ConfirmedTiming!);
        var source = SongClipVisualProtocol.Source(attempt);
        Assert.IsTrue(SongClipVocalDirection.For(source, new(1, 0, 4)).Instrumental);
        Assert.DoesNotContain("PartialLyricTiming", JsonSerializer.Serialize(attempt));
        Assert.DoesNotContain("PartialLyricTiming", JsonSerializer.Serialize(source));
        Assert.IsNull((input with { Lyrics = "另一个版本" }).WithVerifiedTiming(timing).ConfirmedTiming);
        Assert.IsNull((input with { Timings = "" }).WithVerifiedTiming(timing).ConfirmedTiming);
        Assert.IsNull(input.WithVerifiedTiming(timing with { Provider = "other" }).ConfirmedTiming);
    }

    [TestMethod]
    public void TranscriptionAloneDoesNotProveSilenceBeforeTheFirstRecognizedLine()
    {
        var timing = Timing("");
        var source = SongClipVisualProtocol.Source(Imported(timing).WithVerifiedTiming(timing));
        Assert.HasCount(2, source.Lines);
        Assert.IsFalse(SongClipVocalDirection.For(source, new(1, 0, 4)).Instrumental);
    }
}
