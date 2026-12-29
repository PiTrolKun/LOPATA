using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class LightProExplanationTests
{
    private static VideoStructuredAnswer Reply(object answer) =>
        new(JsonSerializer.Serialize(answer), new("test", "Gemma", "1", "director"));

    [TestMethod]
    public async Task StoryReviewRetriesWrongLanguageWithoutTranslatingTheOriginalQuote()
    {
        var draft = new LightProDraft { Story = "На окне надпись «Come home»." };
        var project = new SongClipProject { LightPro = draft, Lyrics = "Come home" };
        int calls = 0;
        var room = new LightRoom(project, new(), (_, _, _, _, thinking, _) =>
        {
            Assert.IsTrue(thinking);
            return Task.FromResult(Reply(new { applied = true, issues = new[]
            {
                new { fragment = "Come home", scope = "story", reason = "Надпись противоречит замыслу.",
                    replacement = ++calls == 1 ? "Remove the lettering from the window." : "Уберите надпись с окна." }
            }}));
        }, true);
        await room.StoryAsync("", false, () => { }, default);
        Assert.AreEqual(2, calls);
        Assert.AreEqual("Come home", draft.Warnings.Single().Fragment);
        Assert.AreEqual("Уберите надпись с окна.", draft.Warnings.Single().Proposal);
        Assert.AreEqual("Come home", project.Lyrics);
    }

    [TestMethod]
    public async Task EnglishRecapLeavesAuthorTextUntouchedAndDiscardsWrongLanguage()
    {
        var draft = new LightProDraft { Idea = "Герой уходит", Suggestion = "Earlier accepted idea" };
        draft.Decisions.Add(new("ending", "When?", "В полдень", false));
        var project = new SongClipProject { LightPro = draft };
        int calls = 0;
        var room = new LightRoom(project, new(), (_, _, _, _, thinking, _) =>
        {
            Assert.IsFalse(thinking);
            calls++;
            return Task.FromResult(Reply(new { suggestion = "The hero leaves at noon.", conflict = "Есть противоречие." }));
        }, false);
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => room.RecapAsync(default));
        Assert.AreEqual("LightPro.ExplanationLanguage", error.Message);
        Assert.AreEqual(2, calls);
        Assert.AreEqual("Earlier accepted idea", draft.Suggestion);
        Assert.AreEqual("Герой уходит", draft.Idea);
        Assert.AreEqual("В полдень", draft.Decisions.Single().Answer);
    }

    [TestMethod]
    public async Task QuestionRetryUsesTheSameBudgetAndAcceptsForeignCharacterNames()
    {
        var draft = new LightProDraft { Topics = ["ending"] };
        draft.Materials.Cards.Add(new() { Name = "Эльфиера" });
        var project = new SongClipProject { LightPro = draft };
        int calls = 0;
        var room = new LightRoom(project, new(), (_, _, _, _, thinking, _) =>
        {
            Assert.IsFalse(thinking);
            return Task.FromResult(Reply(new { question = "Who leaves first?", advice = "", choices = new[]
            {
                new { answer = "Эльфиера", effect = ++calls == 1 ? "В комнате станет пусто." : "The room empties." },
                new { answer = "The singer", effect = "The singer goes home." }
            }}));
        }, false);
        await room.QuestionAsync("Who stays?", false, default);
        Assert.AreEqual(2, calls);
        Assert.AreEqual("Эльфиера", draft.Current!.Options[0].Answer);
        Assert.AreEqual("The room empties.", draft.Current.Options[0].Effect);
        Assert.HasCount(1, draft.Asked);
    }
}
