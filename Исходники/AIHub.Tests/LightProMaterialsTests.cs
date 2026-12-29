using System.Text.Json;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class LightProMaterialsTests
{
    private static LightSpan At(double start, double end) => new() { Start = start, End = end };

    [TestMethod]
    public void OneSingerPreservesGapsSilenceAndTheChosenCharacterAcrossReopen()
    {
        var lead = new LightCard { Name = "A", Parts = ["Ж2"] };
        var guest = new LightCard { Name = "B", Parts = ["М1"], ProposedParts = ["Ж1", "М1"] };
        var song = new LightProMaterials { Duration = 30, Cards = [lead, guest], CueEnds = { [200] = 5, [1800] = 22 } };
        song.AddPart("Ж", "Guest");
        var chosen = song.AddPart("Ж", "Lead");
        song.AddPart("М", "Other");
        song.Assign([At(2, 5), At(25, 27)], ["Ж1", "М1"]);
        song.Assign([At(3, 4)], []);
        song.FixSinglePerformer(chosen, "[00:02.00]First\n[00:18.00]Second");
        song = JsonSerializer.Deserialize<LightProMaterials>(JsonSerializer.Serialize(song))!;
        Assert.IsTrue(song.SinglePerformer);
        Assert.AreEqual("Lead", song.Parts.Single().Name);
        CollectionAssert.AreEqual(new[] { "Ж2" }, song.Cards[0].Parts);
        Assert.IsEmpty(song.Cards[1].Parts);
        Assert.IsEmpty(song.Cards[1].ProposedParts!);
        Assert.AreEqual("B", song.Cards[1].Name);
        Assert.IsTrue(song.Spans.All(x => x.Confirmed));
        Assert.IsFalse(song.Spans.Any(x => x.Overlaps(At(5, 18)) || x.Overlaps(At(22, 25))));
        Assert.IsEmpty(song.Spans.Single(x => x.Start == 3).Parts);
        CollectionAssert.AreEqual(new[] { 2d, 4d, 18d, 25d },
            song.Spans.Where(x => x.Parts.SequenceEqual(["Ж2"])).Select(x => x.Start).ToArray());
        Assert.ThrowsExactly<InvalidOperationException>(() => song.AddPart("М", "Extra"));
        Assert.ThrowsExactly<InvalidOperationException>(() => song.RemovePart("Ж2"));
        Assert.ThrowsExactly<InvalidOperationException>(() => song.Assign([At(2, 5)], ["М1"]));
        song.CueEnds.Clear();
        const string edited = "[00:01.00][М1]A\n[00:15.00][Х1]B";
        song.Lines(edited, suggest: true);
        song.AssignSinglePerformerLines(edited, replaceTiming: true);
        Assert.AreEqual("Ж2", song.Parts.Single().Id);
        Assert.IsTrue(song.Spans.All(x => x.Confirmed && (x.Parts.SequenceEqual(["Ж2"]) || x.Start == 3 && x.End == 4)));
        Assert.IsTrue(song.Spans.Any(x => x.Start == 15));
        Assert.IsFalse(song.Spans.Any(x => x.Start == 18));
    }

    [TestMethod]
    public void SoloWithoutTimingsWaitsForLyricsAndNeverAssumesContinuousSinging()
    {
        var song = new LightProMaterials { Duration = 120 };
        song.FixSinglePerformer(new LightPart { Id = "М1", Name = "A" }, "");
        Assert.IsEmpty(song.Spans);
        song.AssignSinglePerformerLines("[00:10.00]A\n[00:30.00]B", replaceTiming: true);
        Assert.HasCount(2, song.Spans);
        Assert.AreEqual(10d, song.Spans[0].Start);
        Assert.IsTrue(song.Spans.All(x => x.Parts.SequenceEqual(["М1"]) && x.Confirmed));
    }

    [TestMethod]
    public void NumberingUsesExplicitTagsOnlyAndSurvivesRenameDeleteAndReopen()
    {
        var song = new LightProMaterials { Duration = 15 };
        var rows = song.Lines("[00:00.00][Spoken Female]a\n[00:04.25][Ж2]b\n[00:08.00][М1+Ж2]c", true);
        Assert.AreEqual(3, rows.Count);
        Assert.AreEqual(2, song.Parts.Count);
        Assert.AreEqual(2, song.Spans.Count);
        Assert.IsFalse(song.Spans[0].Confirmed);
        Assert.AreEqual(4.25, song.Spans[0].Start);
        Assert.AreEqual(15d, song.Spans[1].End);
        var added = song.AddPart("Ж", "A");
        Assert.AreEqual("Ж3", added.Id);
        song.Parts.Single(x => x.Id == "Ж2").Name = "B";
        song.RemovePart(added.Id);
        song = JsonSerializer.Deserialize<LightProMaterials>(JsonSerializer.Serialize(song))!;
        Assert.AreEqual("Ж4", song.NextId("Ж"));
        Assert.AreEqual("М2", song.NextId("М"));
        Assert.AreEqual("B", song.Parts.Single(x => x.Id == "Ж2").Name);
        CollectionAssert.AreEqual(new[] { "М1", "Ж2" }, song.Spans[1].Parts);
    }

    [TestMethod]
    public void MultiSelectAndSubLinesKeepUnselectedFragmentsAndAuthorChoices()
    {
        var song = new LightProMaterials { Duration = 30 };
        song.AddPart("Ж", "A");
        song.AddPart("М", "B");
        song.Assign([At(1, 9), At(21, 28)], ["Ж1"]);
        song.Assign([At(5, 6), At(23, 24)], ["М1", "Ж1"]);
        Assert.AreEqual(6, song.Spans.Count);
        Assert.AreEqual(5d, song.Spans[0].End);
        Assert.AreEqual(6d, song.Spans[2].Start);
        Assert.IsFalse(song.Spans.Any(x => x.Overlaps(At(9, 21))));
        song.Lines("[00:01.00][М1]A\n[00:21.00][М1]A", true);
        Assert.AreEqual(6, song.Spans.Count);
        CollectionAssert.AreEqual(new[] { "М1", "Ж1" }, song.Spans[1].Parts);
        Assert.IsTrue(song.Spans.All(x => x.Confirmed));
    }

    [TestMethod]
    public void SilenceIsDifferentFromUnknownAndRemovingVoiceDoesNotInferSilence()
    {
        var song = new LightProMaterials { Duration = 15 };
        song.AddPart("М", "Voice");
        song.Assign([At(0, 15)], ["М1"]);
        song.Assign([At(1, 3)], []);
        song.Assign([At(9, 12)], null);
        Assert.AreEqual(4, song.Spans.Count);
        Assert.IsFalse(song.Spans.Any(x => x.Overlaps(At(9, 12))));
        song.RemovePart("М1");
        Assert.AreEqual(1, song.Spans.Count);
        Assert.AreEqual(1d, song.Spans[0].Start);
        Assert.IsEmpty(song.Spans[0].Parts);
    }

    [TestMethod]
    public void VerifiedLrcEndsDoNotExtendAcrossAnInstrumentalGap()
    {
        var song = new LightProMaterials { Duration = 22, CueEnds = { [145] = 4.7 } };
        var lines = song.Lines("[00:01.45][М1]a\n[00:20.00]b", true);
        Assert.AreEqual(4.7, lines.First().Interval.End);
        Assert.IsFalse(song.Spans.Any(x => x.Overlaps(At(5, 20))));
    }

    [TestMethod]
    public void CrossCardEventOrderSurvivesReopeningAndDoesNotReassignVocals()
    {
        var lead = new LightCard { Parts = ["Ж1"] };
        var other = new LightCard();
        var song = new LightProMaterials { Cards = [lead, other] };
        song.AddEvent(lead);
        song.AddEvent(lead);
        song.AddEvent(other);
        var target = other.Events.Single();
        song.MoveEvent(target, lead.Events[1]);
        var restored = JsonSerializer.Deserialize<LightProMaterials>(JsonSerializer.Serialize(song))!;
        Assert.AreEqual(target.Id, restored.OrderedEvents()[1].Id);
        CollectionAssert.AreEqual(new[] { "Ж1" }, restored.Cards[0].Parts);
        Assert.IsEmpty(restored.Cards[1].Parts);
    }

    [TestMethod]
    public void LinkingExistingPartTransfersItWithoutMovingAudioOrRequiredActions()
    {
        var singer = new LightCard { Name = "A", Files = ["a.png", "b.png"], Events =
            [new() { Action = "Opens", Result = "Door ajar", Start = 4, End = 7 }, new() { Action = "Closes" }] };
        var actor = new LightCard { Name = "B" };
        var song = new LightProMaterials { Duration = 12, Cards = [singer, actor] };
        song.AddPart("М", "Solo");
        song.AddPart("Х", "Choir");
        song.Assign([At(2, 8)], ["М1", "Х1"]);
        song.Bind(singer, ["М1", "Х1"]);
        song.Bind(actor, ["Х1"]);
        CollectionAssert.AreEqual(new[] { "М1" }, singer.Parts);
        CollectionAssert.AreEqual(new[] { "Х1" }, actor.Parts);
        CollectionAssert.AreEqual(new[] { "М1", "Х1" }, song.Spans.Single().Parts);
        var restored = JsonSerializer.Deserialize<LightProMaterials>(JsonSerializer.Serialize(song))!;
        Assert.AreEqual(2, restored.Cards[0].Files.Length);
        Assert.AreEqual("Door ajar", restored.Cards[0].Events[0].Result);
        Assert.AreEqual("Closes", restored.Cards[0].Events[1].Action);
        Assert.AreEqual(singer.Events[0].Id, restored.Cards[0].Events[0].Id);
        Assert.ThrowsExactly<ArgumentException>(() => song.Bind(singer, ["Ж5"]));
        Assert.AreEqual(2, song.Parts.Count);
    }
}
