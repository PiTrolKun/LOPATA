using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipChineseLyricsViewTests
{
    private static Task<VideoStructuredAnswer> Answer(string raw, bool partial = false) =>
        Task.FromResult(new VideoStructuredAnswer(raw, new("test", "Test", "v1", "translation"), partial));

    private static string[] Lines(string input)
    {
        using var document = JsonDocument.Parse(input);
        return document.RootElement.GetProperty("lines").Deserialize<string[]>()!;
    }

    private static Task<VideoStructuredAnswer> Translate(string[] lines, Func<string, string> translate) =>
        Answer(JsonSerializer.Serialize(new { translations = lines.Select(sourceLine => new { sourceLine, text = translate(sourceLine) }) }));

    [TestMethod]
    public async Task OnlyUncachedHanLinesAreSentOnceWithExactKeys()
    {
        string[] lines = ["", "Куплет", "  风！ ", "風", "海", "  风！ ", "雨", "雲", "山", "River", "月", "星", "风！", "風"];
        var cache = new Dictionary<string, string>(StringComparer.Ordinal) { ["海"] = "Море" };
        var requests = new List<string[]>();
        Task<VideoStructuredAnswer> Generate(string system, string input, object schema, int tokens, CancellationToken token)
        {
            Assert.Contains("Russian", system);
            var group = Lines(input);
            requests.Add(group);
            var array = JsonSerializer.SerializeToElement(schema).GetProperty("json_schema").GetProperty("schema")
                .GetProperty("properties").GetProperty("translations");
            Assert.AreEqual(group.Length, array.GetProperty("minItems").GetInt32());
            Assert.AreEqual(group.Length, array.GetProperty("maxItems").GetInt32());
            CollectionAssert.AreEqual(group, array.GetProperty("items").GetProperty("properties")
                .GetProperty("sourceLine").GetProperty("enum").Deserialize<string[]>()!);
            return Translate(group, key => key == "  风！ " ? "Ветер!" : "Перевод");
        }

        await SongClipChineseLyricsView.TranslateAsync(lines, true, cache, Generate, default);
        await SongClipChineseLyricsView.TranslateAsync(lines, true, cache, Generate, default);
        CollectionAssert.AreEqual(new[] { "  风！ ", "風", "雨", "雲", "山", "月", "星", "风！" }, requests.SelectMany(r => r).ToArray());
        CollectionAssert.AreEqual(new[] { 6, 2 }, requests.Select(r => r.Length).ToArray());
        Assert.AreEqual("Ветер!", cache["  风！ "]);
        Assert.AreEqual("Перевод", cache["风！"]);
        Assert.AreEqual("Море", cache["海"]);
        Assert.HasCount(9, cache);
    }

    [TestMethod]
    public async Task SwappedRowsAreDiscardedAndRetriedInSmallerBatches()
    {
        var expected = new Dictionary<string, string> { ["山"] = "Mountain", ["河"] = "River", ["月"] = "Moon", ["星"] = "Star" };
        var cache = new Dictionary<string, string>();
        var sizes = new List<int>();
        await SongClipChineseLyricsView.TranslateAsync(expected.Keys, false, cache, (system, input, _, _, _) =>
        {
            Assert.Contains("English", system);
            var group = Lines(input);
            sizes.Add(group.Length);
            if (sizes.Count == 1) return Translate(group.Reverse().ToArray(), _ => "Wrong");
            if (sizes.Count == 2) Assert.IsEmpty(cache);
            return Translate(group, key => expected[key]);
        }, default);
        CollectionAssert.AreEqual(new[] { 4, 2, 2 }, sizes);
        foreach (var pair in expected) Assert.AreEqual(pair.Value, cache[pair.Key]);
    }

    [TestMethod]
    [DataRow("not JSON", false, false)]
    [DataRow("""{"translations":[]}""", false, false)]
    [DataRow("""{"translations":[{"sourceLine":"月","text":"Wind"}]}""", false, false)]
    [DataRow("""{"translations":[{"sourceLine":"风 ","text":"Wind"}]}""", false, false)]
    [DataRow("""{"translations":[{"sourceLine":"风","text":"Wind","extra":1}]}""", false, false)]
    [DataRow("""{"translations":[{"sourceLine":"风","text":"Wind"}]}""", false, true)]
    [DataRow("""{"translations":[{"sourceLine":"风","text":"Ветер"}]}""", false, false)]
    [DataRow("""{"translations":[{"sourceLine":"风","text":"Wind"}]}""", true, false)]
    [DataRow("""{"translations":[{"sourceLine":"风","text":"Ветер 风"}]}""", true, false)]
    public async Task InvalidSingleReplyNeverBecomesACaption(string raw, bool russian, bool partial)
    {
        var cache = new Dictionary<string, string>();
        var calls = 0;
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            SongClipChineseLyricsView.TranslateAsync(["风"], russian, cache, (_, _, _, _, _) =>
            {
                ++calls;
                return Answer(raw, partial);
            }, default));
        Assert.AreEqual("SongClip.Screenwriter.TranslationInvalid", error.Message);
        Assert.AreEqual(1, calls);
        Assert.IsEmpty(cache);
    }

    [TestMethod]
    public async Task DuplicateKeysCannotPoisonTheCacheOrCauseRecursiveRetries()
    {
        var cache = new Dictionary<string, string>();
        var calls = 0;
        var error = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            SongClipChineseLyricsView.TranslateAsync(["风", "雨", "雲", "山"], false, cache, (_, input, _, _, _) =>
            {
                ++calls;
                var group = Lines(input);
                group[^1] = group[0];
                return Translate(group, _ => "Wind");
            }, default));
        Assert.AreEqual("SongClip.Screenwriter.TranslationInvalid", error.Message);
        Assert.AreEqual(2, calls);
        Assert.IsEmpty(cache);
    }

    [TestMethod]
    public async Task CancellationDiscardsAnOtherwiseValidReply()
    {
        var cache = new Dictionary<string, string>();
        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() =>
            SongClipChineseLyricsView.TranslateAsync(["风", "雨"], false, cache, (_, input, _, _, token) =>
            {
                Assert.AreEqual(cancel.Token, token);
                cancel.Cancel();
                return Translate(Lines(input), _ => "Weather");
            }, cancel.Token));
        Assert.IsEmpty(cache);
    }
}
