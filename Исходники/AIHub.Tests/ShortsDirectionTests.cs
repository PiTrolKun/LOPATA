using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.Shorts;

namespace AIHub.Tests;

[TestClass]
public sealed class ShortsDirectionTests
{
    [TestMethod]
    public async Task CameraAfterSpeechAndPhotoAreTranslatedWithoutGivingTheModelAnySpokenWords()
    {
        const string literal = "<d>[Russian] Уже? Да?!  Ещё одну. </d>";
        var scene = ShortsSceneText.From(new(Prompt: "Она произносит фразу (S1) " + literal +
            " . После фразы камера отъезжает.", References: [new("photo", "Женщина в красном")]));
        Dictionary<string, string>? submitted = null;
        var translated = await scene.TranslateAsync((parts, _) =>
        {
            submitted = parts;
            return Task.FromResult(JsonSerializer.Serialize(new
            {
                part1 = "She says", part3 = "The woman in red", part2 = "The camera pulls back after the line."
            }));
        }, default);
        Assert.IsNotNull(submitted);
        CollectionAssert.AreEqual(new[] { "Она произносит фразу", ". После фразы камера отъезжает.", "Женщина в красном" },
            submitted.Values.ToArray());
        var prompt = ShortsDirection.Compose(translated);
        Assert.Contains("<Picture 1>: The woman in red", prompt);
        Assert.Contains("She says (S1) " + literal + " The camera pulls back after the line.", prompt);
        Assert.DoesNotContain("камера", prompt);
        Assert.DoesNotContain("Женщина", prompt);
        Assert.IsFalse(translated.NeedsTranslation);
        Assert.IsTrue(scene.NeedsTranslation);
        Assert.DoesNotContain(literal, ShortsDirection.Compose(translated, continuation: true));
    }

    [TestMethod]
    public async Task EnglishDirectionsAndRussianDialogueOrSignNeedNoTextModel()
    {
        var scene = ShortsSceneText.From(new(Prompt:
            "A woman (S1) says: <d>[Russian] Привет!</d> She points at the sign «Привет» and leaves."));
        Assert.IsFalse(scene.NeedsTranslation);
        Assert.AreSame(scene, await scene.TranslateAsync((_, _) => throw new InvalidOperationException(), default));
        Assert.AreEqual("She (S2) says <d>[Russian] Пора!</d>. Next.", ShortsDirection.MarkSpeech("She says (S2) «Пора!». Next."));
        Assert.AreEqual("(S1) <d>[Russian] Да?</d> Камера едет.", ShortsDirection.MarkSpeech("(S1) <d>Да?</d> Камера едет."));
    }

    [TestMethod]
    public async Task DifferentSpeakersLiteralSignsAndRepeatSurviveTranslation()
    {
        var scene = ShortsSceneText.From(new(Prompt:
            "(S2) говорит «Привет!» Мужчина дважды отвечает «Тише!». На стене надпись «Клуб»."));
        var result = await scene.TranslateAsync((parts, _) => Task.FromResult(
            JsonSerializer.Serialize(parts.ToDictionary(pair => pair.Key, _ => "moves"))), default);
        Assert.Contains("(S2) moves <d>[Russian] Привет!</d>", result.Action);
        Assert.AreEqual(2, result.Action.Split("(S1) moves <d>[Russian] Тише!</d>").Length - 1);
        Assert.Contains("«Клуб»", result.Action);
    }

    [TestMethod]
    [DataRow("{}")]
    [DataRow("{\"part1\":\"<d>[English] Extra words</d>\"}")]
    [DataRow("{\"part1\":\"Camera (S2) says\"}")]
    [DataRow("{\"part1\":\"Камера падает\"}")]
    [DataRow("{\"part1\":\"   \"}")]
    public async Task RejectMissingOrUnsafeDirections(string response)
    {
        var scene = ShortsSceneText.From(new(Prompt: "(S1) <d>[Russian] Ой!</d> Камера падает."));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            scene.TranslateAsync((_, _) => Task.FromResult(response), default));
    }

    [TestMethod]
    public async Task TranslationSavedOnceBeforeH3AndResumedWithoutChangingUserTextOrRoll()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var draft = new ShortsDraft(Prompt: "Кот говорит «Мяу!» и убегает.", OutputPath: files.File("result.mp4"));
        var job = await ShortsJob.SpinAsync(draft, files.Root, 2, default, roll: 121661);
        var original = ShortsJob.Load(job.Id);
        Assert.IsNotNull(original.PendingDirections);
        var translated = await original.PendingDirections.TranslateAsync((_, _) => Task.FromResult(
            JsonSerializer.Serialize(new { part1 = "A cat", part2 = "says", part3 = "and runs away." })), default);
        var model = new OutputModelUse("core", "Qwen", "test", "translation");
        var prepared = original.WithDirections(translated, model);
        prepared.Save();
        var copy = ShortsJob.Load(job.Id);
        Assert.AreEqual(model, copy.DirectionModel);
        Assert.IsNull(copy.PendingDirections);
        Assert.AreEqual(original.Roll, copy.Roll);
        Assert.AreEqual(original.Output, copy.Output);
        Assert.AreNotEqual(original.Description!.Run.InputHash, copy.Description!.Run.InputHash);
        Assert.AreEqual(original.Description.Settings.Width, copy.Description.Settings.Width);
        Assert.AreEqual(original.Description.Settings.Height, copy.Description.Settings.Height);
        Assert.AreEqual(2, copy.Description.Items.Length);
        Assert.AreEqual(121661L, copy.Description.Items[0].Seed);
        Assert.Contains("A cat (S1) says <d>[Russian] Мяу!</d> and runs away.", copy.Description.Items[0].Prompt);
        Assert.DoesNotContain("<d>", copy.Description.Items[1].Prompt);
        Assert.AreEqual("Кот говорит «Мяу!» и убегает.", draft.Prompt);
        Assert.ThrowsExactly<InvalidDataException>(() => copy.WithDirections(translated, model));
        var old = await ShortsJob.CreateAsync(draft, files.Root, 2, default);
        Assert.IsNull(old.PendingDirections);
        var english = await ShortsJob.SpinAsync(draft with { Prompt = "The cat runs away." }, files.Root, 2, default);
        Assert.IsNull(english.PendingDirections);
    }
}
