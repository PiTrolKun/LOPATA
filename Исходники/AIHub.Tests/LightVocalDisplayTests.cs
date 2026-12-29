using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class LightVocalDisplayTests
{
    private static string Label(string key) => key switch
    {
        "LightPro.Director.Unknown" => "unassigned",
        "LightPro.Director.Pause" => "no vocals",
        "LightPro.Director.NoCues" => "no marked lines",
        _ => throw new ArgumentException(key)
    };

    private static SongClipLyricSource Song(params SongClipLyricCue[] cues) => new("", [], cues, []);

    [TestMethod]
    public void SoloShowsBothPhrasesWithoutWarningOnEdgesOrBetweenWords()
    {
        var materials = new LightProMaterials { Duration = 365, CueEnds = { [6604] = 67.36, [6752] = 68.92 } };
        materials.FixSinglePerformer(new LightPart { Id = "М1" }, "[01:06.04]A\n[01:07.52]B");
        var song = Song(new(66.04, "A") { EndSeconds = 67.36 }, new(67.52, "B") { EndSeconds = 68.92 });
        const double start = 1579d / 24, end = 1660d / 24;
        Assert.AreEqual("М1", LightVocalDisplay.Describe(materials, song, start, end, Label, compact: true));
        Assert.AreEqual("01:06.04–01:07.36 М1 · 01:07.52–01:08.92 М1",
            LightVocalDisplay.Describe(materials, song, start, end, Label));
        Assert.HasCount(5, LightDirector.Slice(materials, start, end));
        Assert.HasCount(2, materials.Spans);
    }

    [TestMethod]
    public void AGapWithinASungLineIsReportedEvenAcrossACut()
    {
        var song = Song(new SongClipLyricCue(1, "A") { EndSeconds = 6 });
        var materials = new LightProMaterials
        {
            Spans = [new() { Start = 1, End = 3, Parts = ["М1"], Confirmed = true },
                new() { Start = 4, End = 6, Parts = ["М1"], Confirmed = true }]
        };
        Assert.AreEqual("00:02.00–00:03.00 М1 · 00:03.00–00:04.00 unassigned · 00:04.00–00:06.00 М1",
            LightVocalDisplay.Describe(materials, song, 2, 8, Label));
        Assert.AreEqual("М1 · unassigned", LightVocalDisplay.Describe(materials, song, 2, 8, Label, true));
        Assert.AreEqual("no marked lines", LightVocalDisplay.Describe(materials, song, 6, 8, Label, true));
    }

    [TestMethod]
    public void AnExplicitBreakOverridesLyricsButUnmarkedTimeIsNotSilence()
    {
        var materials = new LightProMaterials { Spans = [new() { Start = 1, End = 4, Confirmed = true }] };
        var song = Song(new SongClipLyricCue(1, "A") { EndSeconds = 4 });
        Assert.AreEqual("00:01.00–00:04.00 no vocals", LightVocalDisplay.Describe(materials, song, 0, 5, Label));
        Assert.AreEqual("no marked lines", LightVocalDisplay.Describe(materials, song, 4, 9, Label));
        materials.Instrumental = true;
        Assert.AreEqual("no vocals", LightVocalDisplay.Describe(materials, song, 4, 9, Label, true));
    }

    [TestMethod]
    public void PendingAssignmentsRemainVisibleWithoutLyricsAndDoNotDuplicateOverlappingCues()
    {
        var materials = new LightProMaterials
        {
            Spans = [new() { Start = 1, End = 2, Parts = ["М1"] }, new() { Start = 4, End = 5 }]
        };
        var song = Song(new SongClipLyricCue(1.5, "A") { EndSeconds = 2.5 });
        Assert.AreEqual("00:01.00–00:02.50 unassigned · 00:04.00–00:05.00 unassigned",
            LightVocalDisplay.Describe(materials, song, 0, 6, Label));
        Assert.AreEqual("unassigned", LightVocalDisplay.Describe(materials, Song(), 0, 6, Label, true));
    }

    [TestMethod]
    public void LegacyLrcWarnsAtTheStartOnlyUnlessAnEndIsKnown()
    {
        var materials = new LightProMaterials();
        var song = Song(new SongClipLyricCue(2, "A"));
        Assert.AreEqual("no marked lines", LightVocalDisplay.Describe(materials, song, 0, 2, Label));
        Assert.AreEqual("00:02.00 unassigned", LightVocalDisplay.Describe(materials, song, 2, 5, Label));
        Assert.AreEqual("no marked lines", LightVocalDisplay.Describe(materials, song, 5, 9, Label));
        materials.CueEnds.Add(200, 6);
        Assert.AreEqual("00:05.00–00:06.00 unassigned", LightVocalDisplay.Describe(materials, song, 5, 9, Label));
    }

    [TestMethod]
    public void SubcentisecondPrecisionDoesNotCreateAnUnassignedSliverBeforeAnLrcAssignment()
    {
        var materials = new LightProMaterials
        {
            CueEnds = { [200] = 3 },
            Spans = [new() { Start = 2, End = 3, Parts = ["Ж1", "М1"], Confirmed = true },
                new() { Start = 4, End = 5, Parts = ["М1"], Confirmed = true }]
        };
        var song = Song(new SongClipLyricCue(1.998, "A") { EndSeconds = 3 });
        Assert.AreEqual("Ж1 · М1", LightVocalDisplay.Describe(materials, song, 1, 5, Label, true));
    }
}
