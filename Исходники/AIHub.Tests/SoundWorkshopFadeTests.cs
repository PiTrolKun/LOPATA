using AIHub.Controls;
using AIHub.Services;
using System.Reflection;
using System.Windows;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SoundWorkshopFadeTests
{
    // Exercise the same point gestures as the WPF handlers without acquiring
    // the desktop mouse, opening a project or starting an audio device.
    sealed class Editor
    {
        readonly SoundTake _take = new(new float[1600], new float[2000]);
        internal SoundPlan Plan = SoundPlan.Empty with { Offset = -200 };
        internal readonly SoundWave Wave = new() { Range = (10, 70), Loop = (-20, 100) };
        internal int Commits;

        internal Editor(SoundBus bus)
        {
            Wave.FadeBus = bus;
            Wave.Seek = _ => Assert.Fail("Unexpected seek during a fade gesture");
            Wave.Changed = _ => Assert.Fail("Unexpected selection during a fade gesture");
            Wave.FadeChanged = (target, points) =>
            {
                Assert.AreEqual(Wave.FadeBus, target);
                Commits++;
                Plan = Plan with { Mix = Plan.Levels.WithCurve(target, points) };
                Wave.Update(_take, Plan, SoundTool.All[0]);
            };
            Wave.Update(_take, Plan, SoundTool.All[0]);
            Wave.Measure(new Size(1000, 141));
            Wave.Arrange(new Rect(0, 0, 1000, 141));
        }

        internal void Shift(int offset)
        {
            Plan = Plan with { Offset = offset };
            Wave.Update(_take, Plan, SoundTool.All[0]);
        }

        internal void Gesture(string method, params object[] args) =>
            typeof(SoundWave).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(Wave, args);

        internal void Add(double x, double y)
        {
            Gesture("BeginFade", new Point(x, y));
            Gesture("EndFade", new Point(x, y));
        }
    }

    [TestMethod]
    public Task FadeDragCommitsOnceAndPreservesSelectionAndOtherLanes() => ScenarioNavigationTests.Sta(() =>
    {
        var editor = new Editor(SoundBus.Master);
        editor.Add(300, 81);
        FadePoint[] expected = [new(-200, 100), new(100, 50), new(799, 100)];
        CollectionAssert.AreEqual(expected, editor.Plan.Levels.Curve(SoundBus.Master));
        var original = editor.Plan;
        editor.Gesture("BeginFade", new Point(303, 84));
        editor.Gesture("MoveFade", new Point(340, 82));
        editor.Gesture("MoveFade", new Point(403, 99));
        Assert.AreEqual(1, editor.Commits);
        editor.Gesture("EndFade", new Point(403, 99));
        Assert.AreEqual(2, editor.Commits);
        CollectionAssert.AreEqual(expected, original.Levels.Curve(SoundBus.Master));
        expected[1] = new(200, 35);
        CollectionAssert.AreEqual(expected, editor.Plan.Levels.Curve(SoundBus.Master));
        editor.Add(400, 96);
        Assert.AreEqual(2, editor.Commits);
        editor.Wave.FadeBus = SoundBus.Music;
        editor.Add(100, 131);
        Assert.AreEqual(0d, editor.Plan.Levels.FadeAt(SoundBus.Music, -100));
        Assert.AreEqual(100d, editor.Plan.Levels.FadeAt(SoundBus.Voice, -100));
        CollectionAssert.AreEqual(expected, editor.Plan.Levels.Curve(SoundBus.Master));
        Assert.AreEqual((10, 70), editor.Wave.Range);
        Assert.AreEqual((-20, 100), editor.Wave.Loop);
    });

    [TestMethod]
    public Task EndpointsReachSilenceAndEveryPointCanBeRemoved() => ScenarioNavigationTests.Sta(() =>
    {
        var editor = new Editor(SoundBus.Music);
        editor.Add(1, 140);
        editor.Add(999, 131);
        editor.Add(500, 31);
        CollectionAssert.AreEqual(new FadePoint[] { new(-200, 0), new(300, 100), new(799, 0) },
            editor.Plan.Levels.Curve(SoundBus.Music));
        editor.Gesture("RemoveFadePoint", SoundBus.Music, new Point(750, 81));
        Assert.AreEqual(3, editor.Commits);
        editor.Gesture("RemoveFadePoint", SoundBus.Music, new Point(500, 31));
        editor.Gesture("RemoveFadePoint", SoundBus.Music, new Point(999, 131));
        editor.Gesture("RemoveFadePoint", SoundBus.Music, new Point(0, 131));
        Assert.AreEqual(6, editor.Commits);
        Assert.AreEqual(0, editor.Plan.Levels.Curve(SoundBus.Music).Length);
        Assert.AreEqual(100d, editor.Plan.Levels.FadeAt(SoundBus.Music, 300));
    });

    [TestMethod]
    public Task DragCannotOverwriteNeighboursAndLeavingEditCancelsPendingChange() => ScenarioNavigationTests.Sta(() =>
    {
        var editor = new Editor(SoundBus.Voice);
        editor.Add(350, 91);
        editor.Add(600, 41);
        editor.Gesture("BeginFade", new Point(350, 91));
        editor.Gesture("EndFade", new Point(980, 141));
        FadePoint[] expected = [new(-200, 100), new(399, 0), new(400, 90), new(799, 100)];
        CollectionAssert.AreEqual(expected, editor.Plan.Levels.Curve(SoundBus.Voice));
        editor.Gesture("BeginFade", new Point(600, 41));
        editor.Gesture("MoveFade", new Point(650, 61));
        editor.Wave.FadeBus = null;
        editor.Gesture("EndFade", new Point(690, 91));
        Assert.AreEqual(3, editor.Commits);
        CollectionAssert.AreEqual(expected, editor.Plan.Levels.Curve(SoundBus.Voice));
    });

    [TestMethod]
    public Task SelectionCoversBothBackingOnlyEndsAndShiftKeepsHiddenPoints() => ScenarioNavigationTests.Sta(() =>
    {
        var editor = new Editor(SoundBus.Music);
        editor.Add(300, 81);
        editor.Wave.FadeBus = null;
        editor.Gesture("SelectRange", -25, -300, false);
        Assert.AreEqual((-200, -25), editor.Wave.Range);
        editor.Shift(200);
        editor.Gesture("SelectRange", 850, 1500, false);
        Assert.AreEqual((850, 1200), editor.Wave.Range);
        editor.Wave.FadeBus = SoundBus.Music;
        editor.Gesture("BeginFade", new Point(83, 81));
        editor.Gesture("EndFade", new Point(-15, 126));
        var points = editor.Plan.Levels.Curve(SoundBus.Music);
        Assert.AreEqual(-200, points[0].Frame);
        Assert.AreEqual(0, points[1].Frame);
        editor.Add(999, 110);
        editor.Shift(-200);
        editor.Gesture("BeginFade", new Point(999, 31));
        editor.Gesture("EndFade", new Point(1100, 131));
        points = editor.Plan.Levels.Curve(SoundBus.Music);
        Assert.AreEqual(new FadePoint(799, 0), points[^2]);
        Assert.AreEqual(1199, points[^1].Frame);
    });
}
