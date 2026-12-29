using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class LightVocalPolicyTests
{
    private static LightProDraft Brief() => new()
    {
        Idea = "Show the vocalist in the background whenever they sing. Move closer on the chorus.",
        Materials = new()
        {
            Spans = [new() { Start = 4.45, End = 7.65, Parts = ["М1"], Confirmed = true }]
        }
    };

    [TestMethod]
    public async Task OnlyTheAuthorsDecisionsCanRequireTheVocalist()
    {
        var draft = Brief();
        draft.Suggestion = "proposal only";
        draft.Decisions.Add(new("end", "unselected question", "At dawn", false));
        var project = new SongClipProject { LightPro = draft, Lyrics = "song words" };
        var room = new LightRoom(project, new(), (_, input, _, _, _, _) =>
        {
            StringAssert.Contains(input, "in the background");
            StringAssert.Contains(input, "At dawn");
            Assert.IsFalse(input.Contains("proposal only") || input.Contains("unselected question") || input.Contains("song words"));
            var response = input.Contains("allow cutaways")
                ? """{"placement":"free","sentence":0,"closer":false}"""
                : """{"placement":"background","sentence":1,"closer":true}""";
            return Task.FromResult(new VideoStructuredAnswer(response, new("test", "Gemma", "1", "director")));
        }, false);
        draft.VocalPolicy = await room.VocalRequestAsync("", default);
        Assert.IsTrue(draft.VocalPolicy is { Placement: "background", Closer: true });
        var copy = JsonSerializer.Deserialize<LightProDraft>(JsonSerializer.Serialize(draft))!;
        Assert.AreEqual(draft.VocalPolicy, copy.VocalPolicy);
        Assert.IsNull(await room.VocalRequestAsync("allow cutaways", default));
        copy.Change(9);
        Assert.IsNull(copy.VocalPolicy);
    }

    [TestMethod]
    public void OnlyTheTimingLayerDirectsTheSingersMouth()
    {
        const string action = "The vocalist sings with intensity while the singing actor holds a key.";
        Assert.IsFalse(LightDirector.EnglishText(action));
        var staging = LightDirector.UntimedAction(action);
        Assert.AreEqual("The vocalist performs with intensity while the performing actor holds a key.", staging);
        Assert.IsTrue(LightDirector.EnglishText(staging));
        Assert.IsFalse(LightDirector.EnglishText(LightDirector.UntimedAction("ref1 sings.")));
    }

    [TestMethod]
    public void ThreeRepeatedBlocksDoNotNeedAnInternalHook()
    {
        var lines = "one a b c two a b c three a b c".Split(' ');
        var song = new SongClipLyricSource("", lines, lines.Select((s,i) => new SongClipLyricCue(i, s)).ToArray(), []);
        Assert.HasCount(9, LightVocalPolicy.Refrains(song));
    }

    [TestMethod]
    public void RepeatedHookSelectsBothChorusesButNotAnOpeningVerseReprisedAtTheEnd()
    {
        var lines = "one two three call dawn call light more call dawn call light one two three".Split(' ');
        var song = new SongClipLyricSource("", lines, lines.Select((s,i) => new SongClipLyricCue(i, s)).ToArray(), []);
        CollectionAssert.AreEqual(new double[] { 3, 4, 5, 6, 8, 9, 10, 11 },
            LightVocalPolicy.Refrains(song).Select(x => x.StartSeconds).ToArray());
    }

    [TestMethod]
    public void TheSameActionAcrossThreeShotsKeepsItsCastAndGetsTheRightSingerOnlyInTheMiddle()
    {
        var draft = Brief();
        var actor = SongClipDirectionReference.Create("attachments/a.png", "A supporting actor in a blue coat.",
            new() { Category = "support", Role = "none" });
        var singer = SongClipDirectionReference.Create("attachments/b.png", "A singer in a red coat.",
            new() { Role = "leadVocal" });
        draft.Materials.Cards = [new() { Name = "Lead", Parts = ["М1"], Files = [singer.File] }];
        SongClipReference[] refs = [actor, singer];
        var attempt = new SongClipAttempt("a", "p", "song.wav", actor.File, "Song", "", "",
            SongClipProject.DefaultDenoSettings(), "", 1)
        {
            Model = "h3_music_context", NewDirection = true, References = refs, LightPro = true, PlanningVersion = 1
        };
        var grid = new SongClipMontageAnalysis
        {
            DurationSeconds = 12, AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
            Slots = [new(1, 0, 4), new(2, 4, 8), new(3, 8, 12)]
        };
        var note = new Board.Note("carry", "present", "live", 9, "The actor opens the gate.")
            { Result = "The gate is open.", Changes = [], Then = [] };
        var state = new LightProduction
        {
            Board = new(grid, new("test", "Gemma", "1", "director"), [new(0, 1, note)]),
            Style = "A live performance at the castle.",
            Roles = refs.Select((r,i) => new SongClipReferenceRole(i + 1, r.Kind, r.Description)).ToArray(),
            Beats = [new("b001", note, [1], "Gate", "Open", [])],
            Cameras = grid.Slots.Select(_ => new LightCamera("fresh", "wide", "profile",
                "The camera moves slowly.", "The sharp gate fills the frame.", "Look") { VocalFace = false }).ToArray()
        };
        var director = new LightDirector(attempt, null!, grid, draft, (_, _, _, _, _, _) => throw new AssertFailedException(),
            () => { }, (_, _) => { }, x => x);
        var song = SongClipVisualProtocol.Source(attempt);
        draft.VocalPolicy = new("background", false, draft.Idea);
        var shots = director.Plan(state, song).Shots;
        CollectionAssert.AreEqual(new[] { 1, 2 }, shots[1].ReferenceIndices);
        StringAssert.Contains(shots[1].Prompt, "0.4500 to 3.6500 seconds for <Subject 2>");
        StringAssert.Contains(shots[1].Prompt, "opens the gate");
        Assert.IsTrue(shots[1].PerformerVisible);
        foreach (var cutaway in new[] { shots[0], shots[2] })
        {
            CollectionAssert.AreEqual(new[] { 1 }, cutaway.ReferenceIndices);
            Assert.AreEqual("soundtrack", LightDirector.VoiceMode(cutaway.Prompt));
        }
        CollectionAssert.AreEqual(new[] { 1 }, state.Beats[0].Photos);
        draft.Materials.Cards.Clear();
        var error = Assert.ThrowsExactly<InvalidDataException>(() => director.Plan(state, song));
        Assert.AreEqual("LightPro.Vocal.Unlinked", error.Message);
    }
}
