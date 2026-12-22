using Lopata.PcInspector;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Lopata.Inspector.Tests;

[TestClass]
public sealed class DenoTemperatureTests
{
    private static readonly DateTimeOffset Start = DateTimeOffset.UtcNow.AddMinutes(-14);

    private static InspectorEvent Event(int seconds, int idle = 0) => new()
    {
        OperationId = "thermal", Stage = "generating", Engine = "SongClip.Deno",
        Kind = InspectorEventKind.Progress, TimestampUtc = Start.AddSeconds(seconds),
        ProcessId = 12, ProcessStartedUtc = Start,
        DenoProgress = new(10, 2, seconds == 0 ? 0 : 2, 3, 0, 0, idle)
    };

    private static void Measure(DenoTemperatureHistory history, int second, double? degrees,
        string gpu = "B", string worker = "B")
    {
        history.Sample(Start.AddSeconds(second), new GpuConsumer(12, worker, 10, 5, 100),
            new InspectorGpuSample(gpu, "Identical model", 100, 95, 10, 100) { TemperatureCelsius = degrees });
    }

    private static DenoTemperatureHistory Working(double temperature)
    {
        var history = new DenoTemperatureHistory();
        history.Update(Event(0));
        for (var i = 1; i <= 45; i++) Measure(history, i, temperature);
        history.Update(Event(45));
        return history;
    }

    [TestMethod]
    [DataRow(74, 49)]
    [DataRow(55, 43)]
    [DataRow(38, 40)]
    public void SameCardAndPassUseRelativeMediansWithoutChangingOutcome(int working, int recent)
    {
        var history = Working(working);
        var delayed = Event(345, 300);
        for (var i = 46; i <= 345; i++)
        {
            Measure(history, i, i % 20 == 0 ? working : recent);
            Measure(history, i, 95, "A");
        }
        var measured = history.Compare(delayed);
        Assert.IsNotNull(measured);
        Assert.AreEqual("B", measured.Adapter);
        Assert.AreEqual((double)(recent-working), measured.DeltaCelsius);
        Assert.AreEqual((double)recent, measured.RecentP90Celsius);
        Assert.AreEqual(120, measured.RecentSeconds);
        Assert.AreEqual(InspectorOutcome.Unknown, delayed.Outcome);
        Assert.IsNull(history.Compare(delayed with { ProcessId = 99 }));
        Assert.IsNull(history.Compare(delayed with { ProcessStartedUtc = Start.AddSeconds(1) }));
        Assert.IsNull(history.Compare(delayed with { DenoProgress = new(11, 2, 1, 3, 5, 50, 300) }));
        Assert.IsNull(history.Compare(delayed with { DenoProgress = new(10, 1, 1, 8, 0, 0, 300) }));
        history.Update(Event(346) with { Stage = "paused" });
        Assert.IsNull(history.Compare(delayed));
    }

    [TestMethod]
    public void MissingShortStaleOrReassignedReadingsDoNotSupplyAComparison()
    {
        var history = Working(72);
        for (var i = 46; i <= 310; i++) Measure(history, i, null);
        for (var i = 311; i <= 345; i++) Measure(history, i, 43);
        Assert.IsNull(history.Compare(Event(345, 300)));
        for (var i = 346; i <= 446; i++) Measure(history, i, 46);
        Assert.IsNull(history.Compare(Event(461, 416)));
        for (var i = 447; i <= 610; i++) Measure(history, i, 47, "C", "C");
        Assert.IsNull(history.Compare(Event(610, 565)));
    }

    [TestMethod]
    public void InterruptedSensorDoesNotMakeTwoShortIntervalsLookContinuous()
    {
        var history = Working(74);
        for (var i = 225; i <= 267; i++) Measure(history, i, 42);
        for (var i = 268; i <= 302; i++) Measure(history, i, null);
        for (var i = 303; i <= 345; i++) Measure(history, i, 43);
        Assert.IsNull(history.Compare(Event(345, 300)));
        for (var i = 346; i <= 411; i++) Measure(history, i, 44);
        var diagnostic = history.Compare(Event(411, 366));
        Assert.IsNotNull(diagnostic);
        Assert.AreEqual(109, diagnostic.RecentSamples);
        Assert.AreEqual(74d, diagnostic.WorkingMedianCelsius);
    }

    [TestMethod]
    public void JournalReadsLegacyAndNewSamplesAndPreservesMeasurements()
    {
        var folder = Directory.CreateTempSubdirectory("lopata-test-gpu-");
        try
        {
            var store = new InspectorStore(folder.FullName);
            var old = new InspectorGpuSample("A", "Same", 20, 15, 2, 98);
            var other = old with { Adapter = "B", TemperatureCelsius = 48.5 };
            store.Record(new InspectorSample(Start, null, null, null, [old, other]) { WorkerAdapter = "B" });
            var reading = new InspectorDenoTemperature("B", 71.2, 48.5, 49, 42, 105, 118);
            store.Record(Event(345, 300) with { DenoTemperature = reading });
            var report = store.ReadReport();
            CollectionAssert.AreEqual(new[] { old, other }, report.Samples.Single().Gpus);
            Assert.AreEqual(reading, report.Events.Single().DenoTemperature);
            Assert.IsEmpty(report.Notices);
        }
        finally { folder.Delete(true); }
    }
}
