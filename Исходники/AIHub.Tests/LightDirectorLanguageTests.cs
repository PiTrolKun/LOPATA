using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class LightDirectorLanguageTests
{
    [TestMethod]
    [DataRow("Russian", "Герой машет рукой.", "The hat disappears in shot 12.", "В сцене 12 пропадает шляпа.")]
    [DataRow("English", "A girl waves.", "В сцене 12 пропадает шляпа.", "The hat disappears in shot 12.")]
    public async Task OnlyForeignExplanationIsTranslatedUsingInterfaceLanguage(string language, string good,
        string wrong, string corrected)
    {
        int calls = 0;
        var director = new LightDirector(null!, null!, null!, null!, (system, user, _, _, thinking, _) =>
        {
            calls++;
            StringAssert.Contains(system, language);
            Assert.IsFalse(thinking);
            var input = JsonSerializer.Deserialize<Dictionary<string, string>>(user)!;
            Assert.HasCount(1, input);
            Assert.AreEqual(wrong, input["line1"]);
            return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { line1 = corrected }),
                new("test", "Gemma", "1", "director")));
        }, () => { }, (_, _) => { }, _ => language);
        var source = new[] { good, wrong };
        var answer = await director.ExplainAsync(source, default);
        CollectionAssert.AreEqual(new[] { good, corrected }, answer);
        Assert.AreEqual(wrong, source[1]);
        Assert.AreSame(answer, await director.ExplainAsync(answer, default));
        Assert.AreEqual(1, calls);
    }

    [TestMethod]
    public void QuotesMayBeInSongLanguage()
    {
        Assert.IsTrue(LightRules.AuthorText("В строке «Where are you going now?» герой уходит.", true));
        Assert.IsTrue(LightRules.AuthorText("The line “А за окном вовсю салют” implies fireworks.", false));
        Assert.IsFalse(LightRules.AuthorText("The person «Иван» leaves the stage.", true));
    }

    [TestMethod]
    public async Task IncorrectLanguageAfterRetryDoesNotOverwriteTheOriginal()
    {
        int calls = 0;
        var director = new LightDirector(null!, null!, null!, null!, (_, user, _, _, _, _) =>
        {
            calls++;
            return Task.FromResult(new VideoStructuredAnswer(user, new("test", "Gemma", "1", "director")));
        }, () => { }, (_, _) => { }, _ => "English");
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            director.ExplainAsync(["Герой уходит."], default));
        Assert.AreEqual("LightPro.ExplanationLanguage", error.Message);
        Assert.AreEqual(2, calls);
    }

    [TestMethod]
    public void AdapterCompatibilityChecksThePictureRequestIndependentlyOfPromptText()
    {
        Assert.IsFalse(H3MontageReceipt.UsesSingleViews(JsonSerializer.SerializeToElement(
            new { scoreRender = new { shots = new[] { new { prompt = LightDirector.SheetCue } } } })));
        Assert.IsTrue(H3MontageReceipt.UsesSingleViews(JsonSerializer.SerializeToElement(
            new { scoreRender = new { shots = new[] { new { singleViews = new[] { 2 } } } } })));
    }
}
