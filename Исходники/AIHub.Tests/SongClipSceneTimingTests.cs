using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipSceneTimingTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ExpansionRipplesOnlyInTheDirectionOfMotion(bool right)
    {
        var source = Timeline((0, 4), (4, 8), (8, 12), (12, 16.02));
        var change = SongClipSceneTiming.Plan(source, source.Slots, right ? 2 : 3,
            right ? SongClipTimingEdge.End : SongClipTimingEdge.Start, right ? 8.5 : 7.5);
        CollectionAssert.AreEqual(right ? new[] { 3, 4 } : [2, 1], change.ShiftedScenes);
        CollectionAssert.AreEqual(right
            ? Timeline((0, 4), (4, 8.5), (8.5, 12.5), (12.5, 16.02)).Slots
            : Timeline((0, 3.5), (3.5, 7.5), (7.5, 12), (12, 16.02)).Slots, change.After);
        Assert.IsFalse(change.Limited);
        SongClipSceneTiming.Validate(source with { Slots = change.After });
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void InwardEditShortensOnlyTheSelectedSceneAndExpandsItsNeighbor(bool right)
    {
        var source = Timeline((0, 4), (4, 8), (8, 12), (12, 16.02));
        var change = SongClipSceneTiming.Plan(source, source.Slots, right ? 3 : 2,
            right ? SongClipTimingEdge.Start : SongClipTimingEdge.End, right ? 8.5 : 7.5);

        CollectionAssert.AreEqual(right
            ? Timeline((0, 4), (4, 8.5), (8.5, 12), (12, 16.02)).Slots
            : Timeline((0, 4), (4, 7.5), (7.5, 12), (12, 16.02)).Slots, change.After);
        Assert.IsEmpty(change.ShiftedScenes);
        Assert.IsFalse(change.Limited);
        SongClipSceneTiming.Validate(source with { Slots = change.After });
    }

    [TestMethod]
    public void TrimLimitsKeepBothScenesWithinTheirAllowedDuration()
    {
        var source = Timeline((0, 14.75), (14.75, 18), (18, 21));
        var capped = SongClipSceneTiming.Plan(source, source.Slots, 2, SongClipTimingEdge.Start, 15.5);
        Assert.IsTrue(capped.Limited);
        Assert.IsEmpty(capped.ShiftedScenes);
        CollectionAssert.AreEqual(Timeline((0, 15), (15, 18), (18, 21)).Slots, capped.After);

        var oneFrame = Timeline((0, 4), (4, 4 + 1d / source.Fps), (4 + 1d / source.Fps, 8));
        var minimum = SongClipSceneTiming.Plan(oneFrame, oneFrame.Slots, 2, SongClipTimingEdge.Start, 5);
        Assert.IsTrue(minimum.Limited);
        Assert.IsFalse(minimum.Changed);
    }

    [TestMethod]
    public void TrimWithAnExistingGapOnlyChangesTheEditedBoundary()
    {
        var source = Timeline((0, 4), (4.25, 8), (8, 12));
        var change = SongClipSceneTiming.Plan(source, source.Slots, 2, SongClipTimingEdge.Start, 4.75);

        CollectionAssert.AreEqual(Timeline((0, 4), (4.75, 8), (8, 12)).Slots, change.After);
        Assert.IsEmpty(change.ShiftedScenes);
        Assert.IsFalse(change.Limited);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void GapsAbsorbTheRemainderBeforeMoreScenesMove(bool right)
    {
        var source = Timeline((0, 4), (4.25, 7.5), (7.75, 12));
        var change = SongClipSceneTiming.Plan(source, source.Slots, right ? 1 : 3,
            right ? SongClipTimingEdge.End : SongClipTimingEdge.Start, right ? 4.5 : 7.25);
        CollectionAssert.AreEqual(new[] { 2 }, change.ShiftedScenes);
        CollectionAssert.AreEqual(right ? Timeline((0, 4.5), (4.5, 7.75), (7.75, 12)).Slots
            : Timeline((0, 4), (4, 7.25), (7.25, 12)).Slots, change.After);
        Assert.IsFalse(change.Limited);
    }

    [TestMethod]
    public void SongEndsAndMinimumOutputFramesLimitEdits()
    {
        var source = Timeline((0, 4), (4, 8), (8, 8.016));
        var change = SongClipSceneTiming.Plan(source, source.Slots, 1, SongClipTimingEdge.End, 4.5);
        Assert.IsTrue(change.Limited);
        Assert.IsFalse(change.Changed);
        Assert.IsTrue(SongClipSceneTiming.Plan(source, source.Slots, 3, SongClipTimingEdge.End, 9).Limited);

        var longScene = Timeline((0, 14), (14, 18));
        var limited = SongClipSceneTiming.Plan(longScene, longScene.Slots, 1, SongClipTimingEdge.End, 16);
        Assert.IsTrue(limited.Limited);
        Assert.AreEqual(15d, limited.After[0].EndSeconds);
        Assert.AreEqual(18d, limited.After[1].EndSeconds);
    }

    [TestMethod]
    public void LyricIntervalsSpanACutAndPointCuesBelongToTheirStart()
    {
        var source = new SongClipLyricSource("", [],
            [new(1.5, "First") { EndSeconds = 2.5 }, new(2, "Second"), new(3, "[breath]") { IsVocalEvent = true }], []);
        CollectionAssert.AreEqual(new[] { "First" }, SongClipSceneTiming.Lines(source, new(1, 0, 2)));
        CollectionAssert.AreEqual(new[] { "First", "Second" }, SongClipSceneTiming.Lines(source, new(2, 2, 4)));
        Assert.IsEmpty(SongClipSceneTiming.Lines(source, new(3, 4, 6)));
    }

    private static SongClipMontageAnalysis Timeline(params (double Start, double End)[] spans) => new()
    {
        DurationSeconds = spans[^1].End, AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
        Slots = spans.Select((span, i) => new SongClipMontageSlot(i + 1, span.Start, span.End)).ToArray()
    };
}
