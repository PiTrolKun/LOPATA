using AIHub.Controls;
using AIHub.Services;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SoundWorkshopSwitchTests
{
    [TestMethod]
    [DataRow("ru", false)]
    [DataRow("en", true)]
    public Task CardPowerKeepsMembershipAndShelfRemovesEvenWhenBypassed(string language, bool local)
        => ScenarioNavigationTests.Sta(() =>
    {
        var strings = new LocalizationService();
        strings.Load(language);
        using var view = new SoundWorkshopView(strings.T, null, () => {}, _ => {});
        view.Resources["LineBrush"] = Brushes.DimGray;
        var tool = SoundTool.Get("reverb");
        var room = tool.Create() with { Value = 92, Locked = true };
        var other = SoundTool.Get("tune").Create();
        var original = new SoundPlan([room, other], []);
        // No real project, audio device, timers or draft files.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        FieldInfo Field(string name) => typeof(SoundWorkshopView).GetField(name, flags)!;
        void Call(string name, params object[] args) =>
            typeof(SoundWorkshopView).GetMethod(name, flags)!.Invoke(view, args);
        SoundPlan Plan() => (SoundPlan)Field("_plan").GetValue(view)!;
        Field("_take").SetValue(view, new SoundTake(new float[24000], []));
        Field("_plan").SetValue(view, original);
        view.Wave.Range = (2000, 8000);
        Call("CreateCatalog");
        Call("Select", tool, false);
        Call("RefreshBar");

        static Button Find(DependencyObject root, string id) =>
            ScenarioNavigationTests.LogicalDescendants(root).OfType<Button>()
                .Single(b => AutomationProperties.GetAutomationId(b) == "SoundWorkshop." + id);
        static void Click(Button b)
        {
            Assert.IsTrue(b.IsEnabled);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        var toggle = Find(view.Catalog, "Switch.reverb");
        void Check(bool included, bool enabled)
        {
            var chain = Plan().At(5000);
            Assert.AreEqual(included, chain.Any(e => e.Id == room.Id));
            Assert.AreEqual(enabled, chain.Any(e => e.Id == room.Id && e.Enabled));
            Assert.AreEqual(other, chain.Single(e => e.Id == other.Id));
            Assert.AreEqual(included ? 2 : 1, view.Chain.Children.Count);
            var thumb = (FrameworkElement)((Border)toggle.Content).Child;
            Assert.AreEqual(included ? HorizontalAlignment.Right : HorizontalAlignment.Left, thumb.HorizontalAlignment);
            var key = included ? "SoundWorkshop.Remove" : "SoundWorkshop.AddEffect";
            Assert.AreNotEqual(key, strings.T(key));
            Assert.AreEqual(strings.T(key) + " · " + strings.T("SoundWorkshop.reverb"), toggle.ToolTip);
            if (local) CollectionAssert.AreEqual(original.Global, Plan().At(0));
        }

        // Exercise the selected phrase even with playback outside it.
        if (local) Click(Find(view.Regions, "Selection"));
        Check(true, true);
        Click(Find(view.Chain.Children[0], "Power"));
        Check(true, false);
        CollectionAssert.AreEqual(new[] { room with { Enabled = false }, other }, Plan().At(5000));
        Click(Find(view.Editor, "Power"));
        Check(true, true);
        CollectionAssert.AreEqual(original.Global, Plan().At(5000));
        Click(Find(view.Chain.Children[0], "Power"));
        Click(toggle);
        Check(false, false);
        Click(Find(view.Transport, "Undo"));
        Check(true, false);
        CollectionAssert.AreEqual(new[] { room with { Enabled = false }, other }, Plan().At(5000));
        Click(Find(view.Transport, "Redo"));
        Check(false, false);
        if (local)
        {
            Click(Find(view.Regions, "Whole"));
            Assert.AreEqual(2, view.Chain.Children.Count);
            Click(Find(view.Regions, "Selection"));
            Check(false, false);
        }
        Click(toggle);
        Check(true, true);
        Assert.AreEqual(tool.Create(), Plan().At(5000).Single(e => e.Id == tool.Id));
        Click(toggle);
        Check(false, false);
        Click(toggle);
        Click(Find(view.Editor, "Remove"));
        Check(false, false);
    });

    [TestMethod]
    public void LocalRemovalPreservesOtherAutomationAndFutureSongEditsAfterSaving()
    {
        var gain = new SoundEffect("gain", 6);
        var echo = new SoundEffect("echo", 20);
        var plan = new SoundPlan([gain, echo], [])
            .Set([echo with { Value = 62 }], (3000, 5000), false)
            .SetState("gain", SoundEffectState.Removed, (2000, 6000));
        var saved = JsonSerializer.Deserialize<SoundPlan>(JsonSerializer.Serialize(plan))!;
        var updated = saved.Set([echo with { Value = 28 }], null, false);
        Assert.AreEqual(gain, updated.At(1999).Single(e => e.Id == "gain"));
        Assert.AreEqual(28, updated.At(2500).Single().Value);
        Assert.AreEqual(62, updated.At(4000).Single().Value);
        Assert.AreEqual(28, updated.At(5500).Single().Value);
        Assert.AreEqual(gain, updated.At(6000).Single(e => e.Id == "gain"));
        var restored = updated.Set([gain], (2000, 6000), false);
        Assert.AreEqual(gain, restored.At(4000).Single(e => e.Id == "gain"));
        Assert.AreEqual(62, restored.At(4000).Single(e => e.Id == "echo").Value);
    }

    [TestMethod]
    public void OldProjectsAndLocallyReorderedChainsKeepTheirOverrides()
    {
        const string oldPlan = """
            {"Global":[{"Id":"gain","Value":2}],"Regions":[
                {"Start":1000,"End":5000,"Effects":[{"Id":"gain","Value":4},{"Id":"echo","Value":20}],"Full":true}]}
            """;
        var plan = JsonSerializer.Deserialize<SoundPlan>(oldPlan)!;
        var off = plan.SetState("gain", SoundEffectState.Bypassed, (1000, 5000));
        Assert.IsFalse(off.At(2500)[0].Enabled);
        Assert.AreEqual(4, off.At(2500)[0].Value);
        var removed = off.SetState("gain", SoundEffectState.Removed, (1000, 5000));
        Assert.AreEqual("echo", removed.At(2500).Single().Id);
        Assert.AreEqual(2, removed.At(5000).Single().Value);
        var song = off.SetState("gain", SoundEffectState.Removed, null);
        Assert.IsEmpty(song.Global);
        CollectionAssert.AreEqual(off.At(2500), song.At(2500));
    }

    [TestMethod]
    public void LocalPowerPreservesDifferentSettingsAndGaps()
    {
        var room = new SoundEffect("reverb", 91);
        var plan = SoundPlan.Empty.Set([room], (1000, 8000), false)
            .Set([room with { Value = 11, Locked = true }], (3000, 6000), false);
        var off = plan.SetState(room.Id, SoundEffectState.Bypassed, (2000, 9000));
        var on = off.SetState(room.Id, SoundEffectState.Enabled, (2000, 9000));
        foreach (var frame in new[] { 1500, 2500, 4000, 7500, 8500 })
        {
            var before = plan.At(frame);
            CollectionAssert.AreEqual(before.Select(e => e with { Enabled = frame < 2000 }).ToArray(), off.At(frame));
            CollectionAssert.AreEqual(before, on.At(frame));
        }
        Assert.IsEmpty(SoundPlan.Empty.Set([room], (0, 7000), false).SetState(room.Id, SoundEffectState.Removed, (0, 7000)).Regions);
    }

    [TestMethod]
    public void PowerCoversInternalBoundariesWithoutUnmutedSamplesOrNewEditsOnEachClick()
    {
        var gain = new SoundEffect("gain", 6);
        var plan = new SoundPlan([gain], []).Set([gain with { Value = 9 }], (3000, 5000), false);
        var off = plan.SetState(gain.Id, SoundEffectState.Bypassed, (1000, 7000));
        var dry = Enumerable.Repeat(.1f, 16000).ToArray();
        var samples = SoundRenderer.Render(dry, off, 0, 8000, default).Samples;
        for (int i = 1500; i < 6500; i++)
            Assert.AreEqual(.1f, samples[2 * i], 1e-6f, $"frame {i}");
        var on = off.SetState(gain.Id, SoundEffectState.Enabled, (1000, 7000));
        Assert.HasCount(off.Regions.Length, on.Regions);
        var original = SoundRenderer.Render(dry, plan, 0, 8000, default).Samples;
        CollectionAssert.AreEqual(original, SoundRenderer.Render(dry, on, 0, 8000, default).Samples);
    }

    [TestMethod]
    public void RemovedAndBypassedGainBothLeaveOriginalAudioInTheSelection()
    {
        var gain = new SoundEffect("gain", 6);
        var plan = new SoundPlan([gain], []);
        var muted = plan.SetState(gain.Id, SoundEffectState.Bypassed, (2000, 6000));
        var removed = muted.SetState("gain", SoundEffectState.Removed, (2000, 6000));
        var dry = Enumerable.Repeat(.1f, 16000).ToArray();
        var a = SoundRenderer.Render(dry, muted, 0, 8000, default);
        var b = SoundRenderer.Render(dry, removed, 0, 8000, default);
        CollectionAssert.AreEqual(a.Samples, b.Samples);
        Assert.AreEqual(.1f, b.Samples[8000], 1e-6f);
        Assert.IsTrue(b.Samples[2000] > .19f && b.Samples[14000] > .19f);
        Assert.AreEqual(0, removed.DisplayValue("gain", 4000, SoundWorkshopAudio.Rate));
    }
}
