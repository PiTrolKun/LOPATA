using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using AIHub.Controls;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    [DataRow("ru", false)]
    [DataRow("en", true)]
    public Task RestoreProgressKeepsTilesOutOfBothJournalAndErrors(string language, bool batch) => OnUi(() =>
    {
        using var fixture = new Fixture(language);
        var control = fixture.Control(fixture.Project());
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        const string stream = "STREAM {'name': '2', 'shape': [192, 193, 1152, 2048], 'decoder': 'lrdec'}";
        var type = typeof(SongClipControl);
        var queue = type.GetMethod("QueueGenerationProgress", flags)!;
        var flush = type.GetMethod("FlushGenerationProgress", flags)!;
        var log = Find<TextBox>(control, "Log");
        void Send(string message, double progress = 0)
        {
            queue.Invoke(control, [progress, message]);
            if (!batch) flush.Invoke(control, [false]);
        }
        void Flush() => flush.Invoke(control, [false]);
        string Status() => (string)type.GetField("_stage", flags)!.GetValue(control)!;
        string Start(int index) => JsonSerializer.Serialize(new { kind = "stage", stage = "ultra-restore", index, total = 24 });
        string Expected(string suffix, params object[] values) => string.Format(fixture.Localize.T("SongClip.Ultra.Restore" + suffix), values);

        var before = log.Text;
        Send(Start(1), .82);
        foreach (var scene in new[] { 1, 2 })
        {
            Send(Start(scene));
            Send(stream);
            if (!batch) Assert.AreEqual(Expected("Status", scene, 24), Status());
            for (var k = 1; k <= 15; k++)
            {
                Send($"{scene}: decode tile {k}/15");
                if (!batch) Assert.AreEqual(Expected("Tile", scene, 24, k, 15), Status());
            }
        }
        Send(Start(3));
        Flush();
        Assert.AreEqual(Expected("Status", 3, 24), Status());
        var lines = log.Text[before.Length..].Trim().Split('\n').Select(l => l.Trim()).ToArray();
        CollectionAssert.AreEqual(Enumerable.Range(1, 3).Select(i => Expected("", i, 24)).ToArray(), lines);
        Assert.AreEqual(.82, (double)type.GetField("_fraction", flags)!.GetValue(control)!, 1e-7);

        Send(Start(17));
        Send("17: decode tile 5/6");
        Flush();
        var stable = log.Text;
        foreach (var late in new[] { stream, Start(16), "16: decode tile 6/6", "17: decode tile 4/6",
                     "17: decode tile 7/6", "17: decode tile 5/6", "17: decode tile 6/15", "17: decode tile ?/6" })
        {
            Send(late);
            Flush();
            Assert.AreEqual(stable, log.Text);
            Assert.AreEqual(Expected("Tile", 17, 24, 5, 6), Status());
        }
        Send("17: decode tile 6/6");
        Flush();
        Assert.AreEqual(Expected("Tile", 17, 24, 6, 6), Status());
        Send("""{"kind":"stage","stage":"montage-assembly","message":"Assembly"}""");
        Flush();
        Assert.DoesNotContain(Expected("Tile", 17, 24, 6, 6), Status());
        Send(Start(18));
        Send("STREAM failure: out of memory");
        Send(stream);
        Send("18: decode tile 1/5");
        Flush();
        Assert.Contains("STREAM failure", Status());
        Assert.Contains("STREAM failure", log.Text);
        Assert.DoesNotContain("shape", log.Text);
        Assert.DoesNotContain("decode tile", log.Text);
        Assert.IsFalse(new SongClipRestoreProgress().TryPresent(stream, fixture.Localize.T, out _, out _));
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task DenoProgressJournalKeepsOnlyMidpointAndDelay(string language) => OnUi(() =>
    {
        using var fixture = new Fixture(language);
        var control = fixture.Control(fixture.Project());
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        var queue = typeof(SongClipControl).GetMethod("QueueGenerationProgress", flags)!;
        foreach (var done in new[] { 5, 25, 30, 50 })
            queue.Invoke(control, [.2d, JsonSerializer.Serialize(new
            {
                kind = "deno-block", index = 2, passIndex = 2, step = 1, blocksDone = done, blocksTotal = 50
            })]);
        queue.Invoke(control, [0d, """{"kind":"deno-delay","index":2,"passIndex":2,"idleSeconds":300}"""]);
        queue.Invoke(control, [0d, """{"kind":"deno-ultra-v61","index":3,"skipped":"non_local","candidateTouched":131529,"voxels":387072}"""]);
        queue.Invoke(control, [0d, """{"kind":"deno-ultra-v61","index":4,"compact":true,"touched":94760,"voxels":387072}"""]);
        typeof(SongClipControl).GetMethod("FlushGenerationProgress", flags)!.Invoke(control, [false]);
        var log = Find<TextBox>(control, "Log").Text;
        Assert.Contains(string.Format(fixture.Localize.T("SongClip.DenoBlock"), 2, 2, 1, 25, 50), log);
        Assert.Contains(string.Format(fixture.Localize.T("SongClip.DenoDelay"), 2, 2, 5), log);
        Assert.Contains(string.Format(fixture.Localize.T("SongClip.Ultra.CorrectionSkipped"), 3, 100d * 131529 / 387072), log);
        Assert.Contains(string.Format(fixture.Localize.T("SongClip.Ultra.CorrectionCompact"), 4, 100d * 94760 / 387072), log);
        Assert.DoesNotContain("30/50", log);
        Assert.DoesNotContain("50/50", log);
    });
}
