using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class ChineseSongTimingTests
{
    private static ExternalSongRequest Request(string lyrics, string file = "song.mp3") => new(file, new string('A', 64), lyrics);
    private static string Heard(params (string Text, int From, int To)[] phrases) =>
        JsonSerializer.Serialize(new { result = new { language = "zh" },
            transcription = phrases.Select(p => new { text = p.Text, offsets = new { from = p.From, to = p.To } }) });

    [TestMethod]
    public void ChineseTextSelectsMandarinButTitlesAreOnlyHints()
    {
        Assert.AreEqual("zh", ExternalSongRecognition.WhisperLanguage(Request("风吹过山谷\n月光如水")));
        Assert.AreEqual("auto", ExternalSongRecognition.WhisperLanguage(Request("", "CoCo Lee - 战歌.mp3")));
        Assert.AreEqual("auto", ExternalSongRecognition.WhisperLanguage(Request("明日の光")));
        Assert.AreEqual("auto", ExternalSongRecognition.WhisperLanguage(Request("Пою о море 海")));
        Assert.IsNull(ExternalSongRecognition.WhisperLanguage(Request("Пою о море", "海.mp3")));
        Assert.IsNull(ExternalSongRecognition.WhisperLanguage(Request("Ночь и туман")));
        Assert.IsNull(ExternalSongRecognition.WhisperLanguage(Request("")));
    }

    [TestMethod]
    public async Task OriginalLinesIncludingUnknownsSurviveMetadataAndOnlyObservedRepeatsAreTimed()
    {
        const string lyrics = "[Verse]\n  风吹过山谷！\n\n月光如水\n风吹过山谷！";
        var result = ChineseSongTiming.Read(Heard(("風吹過", 50, 180), ("山谷", 180, 400),
            ("星星眨眼睛", 450, 600), ("風吹過山谷", 700, 950)), lyrics, 1, default);
        Assert.AreEqual("partial", result.State);
        Assert.HasCount(2, result.Lines);
        Assert.AreEqual(lyrics.LastIndexOf('风'), result.Lines[1].SourceStart);
        Assert.AreEqual(.4, result.Lines[0].EndSeconds);
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var raw = Path.Combine(files.Root, "base.wav");
        var copy = Path.Combine(files.Root, "中文.wav");
        MusicOutputTests.WriteWave(raw);
        var timing = ExternalSongPreparation.CreateTiming(Request(lyrics), result,
            await MusicLyricsTimingMetadata.AudioPayloadHashAsync(raw, default));
        timing.Validate();
        await MusicLyricsTimingMetadata.WriteCopyAsync(raw, copy, timing, default);
        using var probe = JsonDocument.Parse("{}");
        var imported = await SongClipSourceMetadata.ReadAsync(copy, probe.RootElement, default);
        Assert.AreEqual(lyrics, imported.Lyrics);
        Assert.AreEqual("[re:LOPATA]\n[00:00.05]风吹过山谷！\n[00:00.70]风吹过山谷！\n", imported.Timings);
    }

    [TestMethod]
    public void AutomaticInputExcludesLabelsAndKeepsPhrasesBeyondSixMinutes()
    {
        var result = ChineseSongTiming.Read(Heard(("Zither Harp", 0, 9000), ("[音乐]", 9300, 10000),
            ("字幕制作", 12000, 13000), ("夜色温柔", 405000, 408000)), "", 410, default);
        var timing = ExternalSongPreparation.CreateTiming(Request(""), result, new string('C', 64));
        timing.Validate();
        Assert.AreEqual("夜色温柔", timing.SourceLyrics);
        Assert.AreEqual(405d, timing.Lines.Single().StartSeconds);
        Assert.IsEmpty(timing.Lines.Single().Words);
        Assert.AreEqual("approximate", timing.Accuracy);
    }

    [TestMethod]
    public void PhoneticMatchDoesNotReplaceTheWrittenCharactersOrUseEarlierEcho()
    {
        using var keys = new ChineseSongPronunciation();
        if (keys.Pinyin("风吹过山谷").Length == 0) Assert.Inconclusive("Optional Windows transliteration unavailable.");
        const string lyrics = "大漠孤烟天微亮\n月光如水";
        var result = ChineseSongTiming.Read(Heard(("大魔鬼掩铁未来", 100, 800),
            ("大魔鬼掩铁未来", 5000, 6200), ("月光如水", 6300, 7400)), lyrics, 8, default);
        Assert.HasCount(2, result.Lines);
        Assert.AreEqual(5d, result.Lines[0].StartSeconds);
        Assert.AreEqual(lyrics, result.Performance!.Text());
    }

    [TestMethod]
    public void InvalidOrUnrelatedSpeechCannotCreateTimestamps()
    {
        var json = Heard(("星星眨眼睛", 100, 800));
        Assert.IsEmpty(ChineseSongTiming.Read(json, "风吹过山谷", 1, default).Lines);
        Assert.IsEmpty(ChineseSongTiming.Read(json.Replace("\"zh\"", "\"ja\""), "", 1, default).Performance!.Entries);
        Assert.ThrowsExactly<InvalidDataException>(() => ChineseSongTiming.Read(json, "", .2, default));
        Assert.ThrowsExactly<InvalidDataException>(() => ChineseSongTiming.Read("{}", "", 1, default));
        Assert.ThrowsExactly<OperationCanceledException>(() => ChineseSongTiming.Read(json, "", 1, new(true)));
    }
}
