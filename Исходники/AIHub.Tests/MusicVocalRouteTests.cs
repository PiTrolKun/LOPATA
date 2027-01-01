using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicVocalRouteTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task ReopenedJobKeepsVoiceModeWordsLanguageAndSeedsAtWorkerBoundary(bool flash, bool instrumental)
    {
        using var files = new MusicProjectTests.Files();
        var root = Path.Combine(files.Root, "jobs");
        var wishes = new MusicPreferences { Instrumental = instrumental };
        wishes.Select("genres", ["Punk Rock"]);
        wishes.Performers.Add(new("id", "Lead", "", "", "russian", [], [], ""));
        var style = MusicWishPrompt.Build(wishes);
        const string words = "[Verse]\nПроверка голоса\n[Chorus]\nЕщё одна строка";
        var settings = flash ? MusicFlashCatalog.Defaults() : MusicAceCatalog.Defaults();
        settings.Values["seed"] = 834;
        if (flash) settings.Values["lm_seed"] = 275;
        var created = new MusicGenerationJobs(root).Create(files.Root, Path.Combine(files.Root, "audio"),
            "Voice", 1, 45, style, words, expert: settings, wishes: MusicWishSnapshot.Capture(wishes));
        wishes.Instrumental = !instrumental;
        wishes.Performers.Clear();
        var job = new MusicGenerationJobs(root).Load(created.Id);
        var request = MusicGenerationRunner.BuildRequest(job, job.Variants.Single());
        request.Validate();
        Assert.AreEqual(instrumental, request.Wishes!.Instrumental);
        Assert.AreEqual(words, request.Lyrics);
        Assert.AreEqual(style, request.Style);
        StringAssert.Contains(style, instrumental ? "instrumental, no vocals" : MusicWishCatalog.Prompt("language", "russian"));
        if (flash)
        {
            var body = await MusicFlashRequest.CreateAsync(request, false, default);
            Assert.AreEqual(style, body["caption"]!.GetValue<string>());
            Assert.AreEqual(instrumental ? "" : words, body["lyrics"]!.GetValue<string>());
            Assert.AreEqual(834, body["seed"]!.GetValue<int>());
            Assert.AreEqual(275, body["lm_seed"]!.GetValue<int>());
        }
        else
        {
            var body = JsonSerializer.SerializeToElement(MusicAceRequest.Build(request)).GetProperty("params");
            Assert.AreEqual(style, body.GetProperty("caption").GetString());
            Assert.AreEqual(instrumental, body.GetProperty("instrumental").GetBoolean());
            Assert.AreEqual(instrumental ? "[Instrumental]" : words, body.GetProperty("lyrics").GetString());
            Assert.AreEqual(instrumental ? "unknown" : "ru", body.GetProperty("vocal_language").GetString());
            Assert.AreEqual(834, body.GetProperty("seed").GetInt32());
        }
    }
}
