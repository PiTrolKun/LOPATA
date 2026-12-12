using System.IO;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontagePlanTests
{
    private const string SceneWithLyrics = "Close-up of <Subject 1>'s face in the golden light. She sings 'первый куплет' and 'вторая строка' with emotion.";

    [TestMethod]
    public async Task ScreenwriterSeparatesExactLocalLyricsOnFirstResponse()
    {
        using var fixture = new Fixture(10, references: true);
        var attempt = fixture.Attempt with { Timings = "[00:00.10]первый куплет\n[00:02.30]вторая строка\n[00:06.00]припев" };
        var calls = 0;
        var plan = await SongClipMontagePlanning.EnsureCoreAsync(attempt, fixture.Job, fixture.Analysis, new string('a', 64),
            (system, body, _, _) =>
            {
                if (JsonNode.Parse(body)!["slots"] is not null)
                {
                    Assert.Contains("only in lyricAnchors", system);
                    calls++;
                    var answer = Reply(body, references: true);
                    var json = JsonNode.Parse(answer.Text)!;
                    json["shots"]![0]!["prompt"] = SceneWithLyrics;
                    return Task.FromResult(answer with { Text = json.ToJsonString() });
                }
                return Task.FromResult(ReferenceReply());
            }, (_, _) => { }, CancellationToken.None, englishPrompts: true);

        Assert.AreEqual(1, calls);
        var first = plan.Shots[0];
        Assert.AreEqual("Close-up of <Subject 1>'s face in the golden light. She sings the current vocal phrase with emotion.", first.Prompt);
        CollectionAssert.AreEqual(new[] { "первый куплет", "вторая строка" }, first.LyricAnchors);
        CollectionAssert.AreEqual(new[] { 1, 2 }, first.ReferenceIndices);
        Assert.AreEqual(fixture.Analysis.Slots[0].DurationSeconds, first.DurationSeconds);
        Assert.AreEqual("припев", plan.Shots[1].LyricAnchors.Single());
        _ = SongClipMontageProtocol.Validate(plan, attempt, fixture.Analysis, englishPrompts: true);
    }

    [TestMethod]
    [DataRow("«тихий ветер»")]
    [DataRow("‘тихий ветер’")]
    [DataRow("“тихий ветер”")]
    [DataRow("\"тихий ветер\"")]
    [DataRow("'тихий ветер'")]
    public void QuotedLyricDoesNotConsumePossessivesOrOtherQuotes(string quote)
    {
        var prompt = $"The camera follows the singer's face as she sings {quote} under a 'Blue Moon' sign.";
        var result = SongClipMontageProtocol.SeparateQuotedLyrics(prompt, ["тихий ветер"]);
        Assert.AreEqual(prompt.Replace(quote, "the current vocal phrase"), result);
        Assert.AreEqual(prompt, SongClipMontageProtocol.SeparateQuotedLyrics(prompt, []));
        Assert.AreEqual(prompt, SongClipMontageProtocol.SeparateQuotedLyrics(prompt, ["ветер", "Blue Moon"]));
    }

    [TestMethod]
    public void NoRewriteOfEditsCommittedPlansUntrustedLyricsOrPureLyrics()
    {
        using var fixture = new Fixture(10, references: true);
        var attempt = fixture.Attempt with { Timings = "[00:01.00]первый куплет\n[00:03.00]вторая строка\n[00:06.00]припев" };
        var json = JsonNode.Parse(Reply(Body(attempt, fixture.Analysis), references: true).Text)!;
        var row = json["shots"]![0]!;
        void Parse(bool edited = false, bool committed = false) => SongClipMontageProtocol.Parse(json.ToJsonString(),
            attempt, fixture.Analysis, fixture.Analysis.Slots, Assistant, Roles(), supplyTimedAnchors: true,
            allowEditedPrompts: edited, committedStyle: committed, englishPrompts: true);

        row["prompt"] = SceneWithLyrics;
        Assert.AreEqual("SongClip.Screenwriter.EnglishRequired",
            Assert.ThrowsExactly<InvalidDataException>(() => Parse(edited: true)).Message);
        Assert.ThrowsExactly<InvalidDataException>(() => Parse(committed: true));
        row["lyricAnchors"] = new JsonArray("припев", "выдумка");
        foreach (var phrase in new[] { "'припев'", "'выдумка'", "первый куплет", "'первый'", "'другой текст' и 'первый куплет'" })
        {
            row["prompt"] = $"The camera follows <Subject 1> in a wide shot while she sings {phrase}.";
            var error = Assert.ThrowsExactly<InvalidDataException>(() => Parse());
            Assert.Contains("lyricAnchors", (string)error.Data[SongClipPlannerRecovery.RepairInstruction]!, phrase);
        }
        row["prompt"] = "'первый куплет' and 'вторая строка'";
        Assert.ThrowsExactly<InvalidDataException>(() => Parse());
    }
}
