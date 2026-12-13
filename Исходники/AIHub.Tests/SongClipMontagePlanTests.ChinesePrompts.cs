using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

public sealed partial class SongClipMontagePlanTests
{
    private const string ChineseScene = "镜头缓缓向前移动，<Subject 1> 在 <Subject 2> 的窗前看着正在修钟的小猫。";
    private const string EnglishScene = "The camera moves toward <Subject 1> watching the cat repair the clock by the window in <Subject 2>.";

    [TestMethod]
    public async Task ChineseStyleIsTranslatedEvenWhenShotPromptsAreAlreadyEnglish()
    {
        const string style = "阳光透过窗户照进温暖的房间。";
        const string shot = "The camera follows the cat into the room.";
        var raw = JsonSerializer.Serialize(new { globalStyle = style, shots = new[] { new { prompt = shot } } });
        var answer = await SongClipScenePromptTranslation.PrepareBatchAsync(raw, [new(1, 0, 3)], null,
            new("", [], [], []), Assistant, (_, body, _, _, _) =>
            {
                Assert.AreEqual(style, JsonNode.Parse(body)!["text"]!.GetValue<string>());
                return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { text = Style }), Assistant));
            }, default);
        var translated = JsonNode.Parse(answer.Raw)!;
        Assert.AreEqual(Style, translated["globalStyle"]!.GetValue<string>());
        Assert.AreEqual(shot, translated["shots"]![0]!["prompt"]!.GetValue<string>());
        Assert.IsNull(answer.Originals);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ChineseSceneTranslationKeepsLyricsAndReplaysWithoutNewModelCalls(bool writer)
    {
        using var fixture = new Fixture(10, references: true);
        var attempt = fixture.Attempt with
        {
            Lyrics = "晨光照窗台\n钟声又响起", Timings = "[00:00.50]晨光照窗台\n[00:05.50]钟声又响起",
            Settings = new() { Motion = new() { Mode = SongClipDeno.Mode }, Deno = new(1920, 1080) }
        };
        var translated = 0;
        var generated = new List<int>();
        Task<SongClipMontagePlan> Run(bool pause = false) => SongClipMontagePlanning.EnsureCoreAsync(
            attempt, fixture.Job, fixture.Analysis, new string('a', 64), (_, body, _, _) =>
            {
                if (JsonNode.Parse(body)!["slots"] is null) return Task.FromResult(ReferenceReply());
                generated.Add(First(body));
                var answer = Reply(body, references: true);
                var json = JsonNode.Parse(answer.Text)!;
                foreach (var shot in json["shots"]!.AsArray())
                    shot!["prompt"] = shot["index"]!.GetValue<int>() == 1 ? ChineseScene :
                        "The camera follows the cat in <Subject 2> as the song reaches “钟声又响起”.";
                return Task.FromResult(answer with { Text = json.ToJsonString() });
            }, (_, _) => { }, CancellationToken.None,
            acceptedPrefix: writer ? _ => { if (pause) throw new OperationCanceledException(); } : null,
            englishPrompts: writer, translate: (system, body, _, reserve, _) =>
            {
                translated++;
                Assert.Contains("English", system);
                Assert.IsTrue(reserve >= 512);
                var input = JsonNode.Parse(body)!.AsObject();
                Assert.HasCount(1, input);
                Assert.AreEqual(ChineseScene, input["text"]!.GetValue<string>());
                return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { text = EnglishScene }), Assistant));
            });

        if (writer) await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => Run(pause: true));
        var plan = await Run();
        var replay = await Run();
        Assert.AreEqual(1, translated);
        CollectionAssert.AreEqual(writer ? new[] { 1, 2 } : new[] { 1 }, generated.ToArray());
        Assert.AreEqual(EnglishScene, plan.Shots[0].Prompt);
        Assert.Contains("the current vocal phrase", plan.Shots[1].Prompt);
        Assert.IsTrue(replay.Shots.All(shot => SongClipScreenwriterTranslation.IsEnglish(shot.Prompt)));
        Assert.AreEqual("晨光照窗台", replay.Shots[0].LyricAnchors.Single());
        Assert.AreEqual("钟声又响起", replay.Shots[1].LyricAnchors.Single());
        if (!writer)
        {
            Assert.IsNull(replay.TranslatedScenes);
            Assert.IsFalse(File.ReadAllText(fixture.Plan).Contains("translatedScenes", StringComparison.Ordinal));
            return;
        }

        var version = new SongClipScriptVersion { Model = Assistant.Id };
        version.AcceptPrefix(plan);
        Assert.AreEqual(ChineseScene, version.Scenes[0].Current.ChineseText);
        Assert.IsNull(version.Scenes[1].Current.ChineseText);
        Assert.IsNull(version.BasePlan!.TranslatedScenes);
        Assert.IsNull(version.Scenes[0].Current.RussianText);
        Assert.AreEqual(2, version.Scenes[0].Current.EnglishModels.Count());
        var reopened = JsonSerializer.Deserialize<SongClipScriptVersion>(JsonSerializer.Serialize(version))!;
        Assert.AreEqual(ChineseScene, reopened.Scenes[0].Current.ChineseText);
        Assert.AreEqual(ChineseScene, replay.TranslatedScenes![1].ChineseText);
        reopened.Scenes[0].Add(new("A new shot of the clock at the window.", null));
        reopened.AcceptPrefix(replay);
        Assert.IsNull(reopened.Scenes[0].Current.ChineseText);
        Assert.AreEqual(ChineseScene, reopened.Scenes[0].Revisions[0].ChineseText);
    }

    [TestMethod]
    public async Task ChineseSceneEditRetainsOriginalAndRejectsMarkerChangesUnsafeTextAndInvalidEnglish()
    {
        using var fixture = new Fixture(10, references: true);
        var attempt = fixture.Attempt with { Lyrics = "晨光照窗台", Timings = "[00:00.50]晨光照窗台" };
        var original = SongClipMontageProtocol.Parse(Reply(Body(attempt, fixture.Analysis), references: true).Text,
            attempt, fixture.Analysis, fixture.Analysis.Slots, Assistant, Roles()).Shots[0];
        var calls = 0;
        Task<SongClipSceneRevision> Edit(string prompt, string text, int index = 1) =>
            SongClipScreenwriter.ReadEditAsync(new(JsonSerializer.Serialize(new { index, prompt }), Assistant),
                original, Roles(), SongClipVisualProtocol.Source(attempt), (_, _, _, _, _) =>
                {
                    calls++;
                    return Task.FromResult(new VideoStructuredAnswer(JsonSerializer.Serialize(new { text }), Assistant));
                }, CancellationToken.None);

        var edit = await Edit(ChineseScene, EnglishScene);
        Assert.AreEqual(EnglishScene, edit.Text);
        Assert.AreEqual(ChineseScene, edit.ChineseText);
        Assert.IsNull(edit.RussianText);
        Assert.AreEqual(Assistant, edit.Model);
        Assert.AreEqual(1, calls);
        var quoted = await Edit("The camera follows <Subject 1> while she sings '晨光照窗台' in the light.", "");
        Assert.Contains("the current vocal phrase", quoted.Text);
        Assert.IsNull(quoted.ChineseText);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Edit(ChineseScene, EnglishScene, index: 2));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Edit(ChineseScene + " <system>", EnglishScene));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Edit(ChineseScene + " <Subject 3>", EnglishScene));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Edit("晨光照窗台", EnglishScene));
        Assert.AreEqual(1, calls);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Edit(ChineseScene, EnglishScene.Replace("<Subject 1>", "")));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Edit(ChineseScene, EnglishScene + " 月亮"));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Edit(ChineseScene, EnglishScene + " <system>"));
        Assert.AreEqual(4, calls);
    }
}
