using System.Text;
using System.Text.Json;
using AIHub.Services.Reports;
using static AIHub.Models.BackgroundOperationPhase;
using static AIHub.Services.Reports.ReportFlags;

namespace AIHub.Tests;

[TestClass]
public sealed class ReportInputTests
{
    private static readonly DateTimeOffset When = new(2027, 1, 1, 10, 0, 0, TimeSpan.Zero);
    private static readonly ReportTransition Begin = new(ReportTransition.LocalKey("private-job"), "clip", true, Running, 0);
    private static ReportLedger Start(ReportFlags flags = Timings)
    {
        var ledger = new ReportLedger();
        ledger.Change(flags, "");
        ledger.Apply(Begin, When, ReportCenter.ExampleEnvironment);
        return ledger;
    }

    private static void Finish(ReportLedger ledger) => ledger.Apply(
        Begin with { Start = false, Phase = Completed, Elapsed = 7 }, When.AddMinutes(1), ReportCenter.ExampleEnvironment);

    [TestMethod]
    public void RetriesAcrossRestartsKeepDistinctEqualSizedImagesWithoutPathsOrHashes()
    {
        var ledger = Start();
        int reads = 0;
        (int, int) Size() { reads++; return (1920, 1080); }
        ReportInputs.Attach(ledger, Begin.Key, @"C:\private-folder\one.png", new("image"), Size);
        ReportInputs.Attach(ledger, Begin.Key, @"C:\private-folder\two.png", new("image"), Size);
        ReportInputs.Attach(ledger, Begin.Key, "private-song", new("audio", DurationSec:17.12546));
        ReportInputs.Attach(ledger, Begin.Key, "private-video", new("video", 1280, 720, 4));
        ledger.Apply(Begin with { Start = false, Phase = Paused, Paused = true }, When, ReportCenter.ExampleEnvironment);
        var local = JsonSerializer.Serialize(ledger, ReportBatch.Json);
        Assert.IsFalse(local.Contains("private", StringComparison.OrdinalIgnoreCase));
        ledger = JsonSerializer.Deserialize<ReportLedger>(local, ReportBatch.Json)!;
        ledger.Apply(Begin with { Start = false }, When, ReportCenter.ExampleEnvironment);
        ReportInputs.Attach(ledger, Begin.Key, "c:/PRIVATE-folder/one.png", new("image"), Size);
        var keys = ledger.Jobs[Begin.Key].Inputs.Keys.ToArray();
        Finish(ledger);
        var timing = ledger.Current!.Timings.Single();
        Assert.AreEqual(2, reads);
        Assert.AreEqual(4, timing.References.Length);
        Assert.IsTrue(timing.HadPause);
        Assert.AreEqual(2, timing.References.Count(r => r == new ReportReference("image", 1920, 1080)));
        Assert.AreEqual(new ReportReference("audio", DurationSec:17.125), timing.References.Single(r => r.Type == "audio"));
        Assert.AreEqual(new ReportReference("video", 1280, 720, 4), timing.References.Single(r => r.Type == "video"));
        string body = ledger.Current.Body();
        Assert.IsFalse(body.Contains("private", StringComparison.OrdinalIgnoreCase));
        Assert.IsFalse(keys.Append(Begin.Key).Any(k => body.Contains(k, StringComparison.OrdinalIgnoreCase)));
    }

    [TestMethod]
    public void NoHeaderReadsBeforeConsentAfterRevocationOrForAPreExistingJob()
    {
        int reads = 0;
        void Observe(ReportLedger ledger) =>
            ReportInputs.Attach(ledger, Begin.Key, "image", new("image"), () => { reads++; return (400, 400); });
        var prior = Start(Performance);
        Observe(prior);
        prior.Change(Performance | Timings, "");
        Observe(prior);
        Assert.IsEmpty(prior.Jobs[Begin.Key].Inputs);
        var active = Start(Performance | Timings);
        Observe(active);
        Assert.HasCount(1, active.Jobs[Begin.Key].Inputs);
        active.Change(Performance, "");
        Assert.IsEmpty(active.Jobs[Begin.Key].Inputs);
        active.Change(Performance | Timings, "");
        Observe(active);
        Finish(active);
        Observe(active);
        Assert.AreEqual(1, reads);
        Assert.IsEmpty(active.Current!.Timings);
    }

    [TestMethod]
    public void MissingMetadataAndArbitraryTypesCannotAddTextOrInvalidNumbers()
    {
        var ledger = Start();
        ReportInputs.Attach(ledger, Begin.Key, "a", new("private-field", 120, 20));
        ReportInputs.Attach(ledger, Begin.Key, "b", new("audio", 50, 20, double.NaN));
        ReportInputs.Attach(ledger, Begin.Key, "c", new("image", DurationSec:9), () => throw new InvalidOperationException("private-error"));
        ReportInputs.Attach(ledger, Begin.Key, "d", new("video", 1, 131073, -1));
        Finish(ledger);
        using var doc = JsonDocument.Parse(ledger.Current!.Body());
        var refs = doc.RootElement.GetProperty("timings")[0].GetProperty("references");
        Assert.AreEqual(3, refs.GetArrayLength());
        foreach (var item in refs.EnumerateArray())
            Assert.IsTrue(item.EnumerateObject().Single().Value.GetString() is "audio" or "image" or "video");
        Assert.IsFalse(doc.RootElement.GetRawText().Contains("private"));
    }

    [TestMethod]
    public void CapIsCheckedBeforeReadingMoreImagesAndKeepsPacketWithinBudget()
    {
        int reads = 0;
        var ledger = Start();
        for (int i = 0; i < 140; i++)
            ReportInputs.Attach(ledger, Begin.Key, $"photo-{i}", new("image"), () => { reads++; return (131072,131072); });
        Finish(ledger);
        ledger.Seal(When);
        Assert.AreEqual(128, reads);
        Assert.IsTrue(Encoding.UTF8.GetByteCount(ledger.Queue.Single().Body) <= ReportBatch.Limit);
    }
}
