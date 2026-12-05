using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace AIHub.Tests;

[TestClass]
public sealed class MusicFtwPromptTests
{
    [TestMethod]
    public void PlainLyricsUseWishesWithoutAddingLanguageOrSections()
    {
        var preferences = new MusicPreferences { NoChoir = true, NoBacking = true };
        preferences.Select("genres", ["grunge"]);
        var wishes = MusicWishSnapshot.Capture(preferences);
        const string lyrics = "Строка (тихо)\r\nСлово с ударе\u0301нием.\r\n\r\n[Кот поёт]\r\n";

        var prompt = MusicFtwPrompt.Prepare(MusicWishPrompt.Build(preferences), lyrics, wishes);

        Assert.AreEqual("grunge, no choir, no backing vocals", prompt.Style);
        Assert.AreEqual(lyrics.Replace("\r\n", "\n"), prompt.Lyrics);
        Assert.AreEqual("", MusicFtwPrompt.Prepare("", lyrics, null).Style);
    }

    [TestMethod]
    public void SunoStyleAndSingingDirectionsAreSeparatedFromTheWords()
    {
        const string lyrics = "[Russian, 90s Eurodance, 128 BPM]\r\n\r\n" +
            "[Spoken Intro: cheerful voice]\r\nХочешь играть?\r\n[Spoken: skeptical male voice]\r\nДа.\r\n" +
            "[Beat Drop]\r\nЛО-ПА-ТА!\r\n[Verse 1]\r\n(Это часть текста.)\r\n" +
            "[Анна]\r\nПоём!\r\n[Break: music stops, spoken dialogue]\r\nТеперь играем?\r\n" +
            "[Final Chorus: group chant]\r\nПоём!\r\nПоём!\r\n[Spoken Outro: announcer]\r\nКонец.\r\n";
        var preferences = new MusicPreferences();
        preferences.Performers.Add(new("voice", "Анна", "", "", "", [], [], ""));

        var prompt = MusicFtwPrompt.Prepare("bright synth hooks", lyrics, MusicWishSnapshot.Capture(preferences));

        Assert.IsTrue(prompt.Style.StartsWith("Russian, 90s Eurodance, 128 BPM, bright synth hooks", StringComparison.Ordinal));
        StringAssert.Contains(prompt.Style, "spoken intro: cheerful voice");
        StringAssert.Contains(prompt.Style, "spoken intro: Spoken: skeptical male voice");
        StringAssert.Contains(prompt.Style, "beat drop after spoken intro");
        StringAssert.Contains(prompt.Style, "verse 1 voice: Анна");
        StringAssert.Contains(prompt.Style, "break: music stops, spoken dialogue");
        StringAssert.Contains(prompt.Style, "final chorus: group chant");
        Assert.AreEqual("[Intro]\nХочешь играть?\nДа.\nЛО-ПА-ТА!\n[Verse]\n(Это часть текста.)\n" +
            "Поём!\n[Bridge]\nТеперь играем?\n[Chorus]\nПоём!\nПоём!\n[Outro]\nКонец.\n", prompt.Lyrics);
    }

    [TestMethod]
    public void RecognizedDirectionsAreNotMistakenForLeadingStyle()
    {
        var prompt = MusicFtwPrompt.Prepare("", "[Spoken: soft, clear]\n\nРеплика.\n[Pre-Chorus]\nСтрока.", null);
        Assert.AreEqual("opening: Spoken: soft, clear", prompt.Style);
        Assert.AreEqual("\nРеплика.\n[Pre-Chorus]\nСтрока.", prompt.Lyrics);
    }

    [TestMethod]
    public void FtwJobsKeepOriginalAndEffectiveInputsAndRepeatTheirOwnFormat()
    {
        using var files = new MusicProjectTests.Files();
        var jobs = new MusicGenerationJobs(Path.Combine(files.Root, "jobs"));
        var settings = MusicFtwCatalog.Defaults(MusicFtwCatalog.Bf16);
        const string lyrics = "[Style: folk rock]\r\n\r\n[Verse 1]\r\nСтрока.";
        var job = jobs.Create(files.Root, files.Root, "Test", 1, 120, "acoustic guitar", lyrics, expert: settings);
        var loaded = jobs.Load(job.Id);
        Assert.AreEqual(lyrics, loaded.Lyrics);
        Assert.AreEqual("acoustic guitar", loaded.Style);
        Assert.AreEqual(new MusicFtwPrompt("folk rock, acoustic guitar", "[Verse]\nСтрока."), loaded.FtwPrompt);

        var repeat = jobs.Create(files.Root, files.Root, "Test", 1, 120, loaded.Style, loaded.Lyrics,
            loaded.Variants[0], settings, repeatSource: loaded);
        Assert.AreEqual(loaded.FtwPrompt, repeat.FtwPrompt);
        var legacy = jobs.Create(files.Root, files.Root, "Test", 1, 120, loaded.Style, loaded.Lyrics,
            loaded.Variants[0], settings, repeatSource: loaded with { FtwPrompt = null });
        Assert.IsNull(legacy.FtwPrompt);
        Assert.AreEqual(lyrics, legacy.Lyrics);
    }

    [TestMethod]
    public void InstrumentalClearsLyricsOnlyInTheFtwPrompt()
    {
        var preferences = new MusicPreferences { Instrumental = true };
        var prompt = MusicFtwPrompt.Prepare(MusicWishPrompt.Build(preferences), "[Style: funk]\n\nСтрока.",
            MusicWishSnapshot.Capture(preferences));

        Assert.AreEqual("funk, instrumental, no vocals", prompt.Style);
        Assert.AreEqual("", prompt.Lyrics);
    }

    [TestMethod]
    [DataRow(MusicFtwCatalog.Bf16)]
    [DataRow(MusicFtwCatalog.Q8)]
    [DataRow(MusicFtwCatalog.Q6)]
    public void EveryWeightSendsPreparedStyleLyricsAndSeedThroughRuach(string variation)
    {
        using var files = new MusicProjectTests.Files();
        var jobs = new MusicGenerationJobs(Path.Combine(files.Root, "jobs"));
        var settings = MusicFtwCatalog.Defaults(variation);
        const string lyrics = "[Style: Russian, Eurodance]\r\n\r\n[Verse 1]\r\nСлова песни.";
        settings = settings with { Ftw = settings.Ftw! with { ScoreSeed = 123456789 } };
        var job = jobs.Create(files.Root, files.Root, "Comparison", 1, 120, "group vocals", lyrics, expert: settings);
        var loaded = jobs.Load(job.Id);
        var request = MusicGenerationRunner.BuildRequest(loaded, loaded.Variants[0]);
        var json = JsonSerializer.SerializeToElement(MusicFtwWorker.BuildNativeRequest(request, request.EffectiveExpert.Ftw!));

        Assert.AreEqual("Russian, Eurodance, group vocals", json.GetProperty("style").GetString());
        Assert.AreEqual("[Verse]\nСлова песни.", json.GetProperty("lyrics").GetString());
        Assert.AreEqual(123456789, json.GetProperty("abc_seed").GetInt32());
        Assert.AreEqual(1.6, json.GetProperty("cfg_lyrics").GetDouble(), .0001);
        Assert.AreEqual(120, json.GetProperty("duration").GetInt32());
        var common = JsonSerializer.SerializeToElement(MusicFtwWorker.BuildNativeRequest(request,
            request.EffectiveExpert.Ftw! with { SeparateLyricsGuidance = false, ScoreSeed = null }));
        Assert.AreEqual(-1d, common.GetProperty("cfg_lyrics").GetDouble());
        Assert.AreEqual(-2, common.GetProperty("abc_seed").GetInt32());
        Assert.AreEqual(json.GetProperty("style").GetString(), common.GetProperty("style").GetString());
        Assert.AreEqual(json.GetProperty("lyrics").GetString(), common.GetProperty("lyrics").GetString());
        StringAssert.EndsWith(MusicModelVariants.Artifact(files.Root, variation, variation), $"-{MusicFtwCatalog.Format(variation)}.gguf");
        Assert.AreEqual(123456791L, MusicFtwWorker.ReadScoreSeed("""{"abc_seed":123456789,"plan_seed":123456791}"""));
    }
}
