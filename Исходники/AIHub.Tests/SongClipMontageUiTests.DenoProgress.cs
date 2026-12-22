using System.Reflection;
using System.Text.Json;
using System.Windows.Controls;
using AIHub.Controls;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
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
