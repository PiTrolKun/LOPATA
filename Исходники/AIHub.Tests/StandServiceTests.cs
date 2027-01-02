using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class StandServiceTests
{
    internal static IDisposable OwnerAudit()
    {
        var path = AppDataPaths.SettingsPath;
        using var settings = JsonDocument.Parse(File.Exists(path) ? File.ReadAllText(path) : "{}");
        var enabled = !settings.RootElement.TryGetProperty("behavior", out var behavior)
            || !behavior.TryGetProperty("componentAuditEnabled", out var audit) || audit.ValueKind != JsonValueKind.False;
        return ComponentAudit.UseTestStore(ComponentAudit.StoreDirectory, enabled);
    }

    private const string Audio = "AUDIO-01@1";

    [TestMethod]
    public async Task OwnerBenchmarkOptIn()
    {
        var code = Environment.GetEnvironmentVariable("LOPATA_STAND_TEST");
        var root = Environment.GetEnvironmentVariable("LOPATA_STAND_OUT");
        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(root)) Assert.Inconclusive("Manual benchmark only");
        var models = Environment.GetEnvironmentVariable("LOPATA_STAND_MODELS") ?? "";
        using var audit = StandServiceTests.OwnerAudit();
        await EngineSetService.Shared.InitializeAsync();
        var previous = ComponentLicenseGate.ConfirmAsync;
        try
        {
            ComponentLicenseGate.ConfirmAsync = (ids, _) =>
            {
                var policy = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
                    Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
                var receipts = policy.ReadReceipts();
                foreach (var id in ComponentLicenseService.ExpandSelection(ids, policy.Entries))
                    if (!policy.Entries.Any(e => e.Id == id && receipts.Any(r => r.Id == id && r.Terms == e.Terms)))
                        throw new StandFailure("ClipLicense", true);
                return Task.CompletedTask;
            };
            var store = Path.Combine(root, "history");
            var result = await StandService.RunAtAsync(code, models, 1, null, default, store, Path.Combine(root, "scratch"));
            await StandJournal.ExportAsync(store, result, Path.Combine(root, result.FileName), default);
            Console.WriteLine(JsonSerializer.Serialize(result));
            Assert.AreEqual("passed", result.Status, $"{result.Reason} / {result.Step}");
        }
        finally { ComponentLicenseGate.ConfirmAsync = previous; }
    }

    [TestMethod]
    public async Task SketchAdvisorReplaysWithoutModelAndExportsTheRecordedChecks()
    {
        using var temp = new MusicProjectTests.Files();
        var report = Path.Combine(temp.Root, "report");
        var scratch = Path.Combine(temp.Root, "scratch");
        var result = await StandService.RunAtAsync("CHAR3D-06@1", "", 1, null, default, report, scratch);
        Assert.AreEqual("passed", result.Status, result.Reason);
        Assert.AreEqual(result, StandJournal.ReadHistory(report).Single());
        Assert.IsFalse(Directory.EnumerateFileSystemEntries(scratch).Any());
        var path = Path.Combine(temp.Root, result.FileName);
        await StandJournal.ExportAsync(report, result, path, default);
        using var zip = ZipFile.OpenRead(path);
        using var manifest = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        var test = manifest.RootElement.GetProperty("cases").EnumerateArray().Single();
        Assert.AreEqual(CharacterAdvisorStand.Code, test.GetProperty("code").GetString());
        Assert.AreEqual(CharacterAdvisorStand.FixtureHash, test.GetProperty("inputs").GetProperty("advisor").GetString());
        using var checks = JsonDocument.Parse(zip.GetEntry("checks.json")!.Open());
        var steps = checks.RootElement.EnumerateArray().ToArray();
        CollectionAssert.AreEqual(new[] { "prepare", "advisor", "validate" },
            steps.Select(s => s.GetProperty("step").GetString()).ToArray());
        Assert.IsTrue(steps.All(s => s.GetProperty("actual").GetString() == "passed"));
        using var reader = new StreamReader(zip.GetEntry("events.jsonl")!.Open(), Encoding.UTF8);
        var metrics = new Dictionary<string, long>();
        while (await reader.ReadLineAsync() is { } line)
        {
            using var entry = JsonDocument.Parse(line);
            var e = entry.RootElement;
            if (e.GetProperty("status").GetString() == "metric")
                metrics[e.GetProperty("key").GetString()!] = e.GetProperty("value").GetInt64();
        }
        foreach (var key in new[] { "advisor_view", "advisor_face", "advisor_retry", "advisor_conflict" })
            Assert.AreEqual(1L, metrics.GetValueOrDefault(key), key);
    }

    [TestMethod]
    public async Task SafeIsolatedRoundTrip()
    {
        using var temp = new MusicProjectTests.Files();
        var report = Path.Combine(temp.Root, "report");
        var scratch = Path.Combine(temp.Root, "scratch");
        var result = await StandService.RunAtAsync(Audio, temp.Root, 1, null, default, report, scratch);
        Assert.AreEqual("passed", result.Status, result.Reason);
        Assert.AreEqual(result, StandJournal.ReadHistory(report).Single());
        Assert.IsFalse(Directory.EnumerateFileSystemEntries(scratch).Any());
        var path = Path.Combine(temp.Root, result.FileName);
        await StandJournal.ExportAsync(report, result, path, default);
        await Assert.ThrowsAsync<IOException>(() => StandJournal.ExportAsync(report, result, path, default));
        using var zip = ZipFile.OpenRead(path);
        Assert.AreEqual(6, zip.Entries.Count);
        using var meta = JsonDocument.Parse(zip.GetEntry("manifest.json")!.Open());
        using var header = JsonDocument.Parse(zip.GetEntry("result.json")!.Open());
        Assert.AreEqual(meta.RootElement.GetProperty("reference").GetProperty("runId").GetString(),
            header.RootElement.GetProperty("referenceRunId").GetString());
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            var contents = await reader.ReadToEndAsync();
            Assert.IsFalse(contents.Contains(temp.Root.Replace(@"\", @"\\"), StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(contents.Contains(temp.Root, StringComparison.OrdinalIgnoreCase));
        }
        File.AppendAllText(Path.Combine(report, result.RunId, "events.jsonl"), "{}");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            StandJournal.ExportAsync(report, result, path + ".zip", default));
        Assert.IsFalse(File.Exists(path + ".zip"));
    }

    [TestMethod]
    public async Task UnknownRevisionSkippedStageAndInvalidInputNeverPass()
    {
        using var temp = new MusicProjectTests.Files();
        var scratch = Path.Combine(temp.Root, "scratch");
        Task<StandResult> Run(string code, Action<StandRun> act) =>
            StandService.RunAtAsync(code, "", 1, null, default, temp.Root, scratch,
                (run, _, _) => { act(run); return Task.CompletedTask; });
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run("AUDIO-01@2", _ => Assert.Fail()));
        Assert.AreEqual("failed", (await Run(Audio, run => run.Begin("validate"))).Status);
        Assert.AreEqual("failed", (await Run(Audio, run => run.Begin("prepare"))).Status);
        var changed = await Run(Audio, run =>
        {
            foreach (var step in StandService.Cases.Single(c => c.Code == Audio).Steps)
            {
                run.Begin(step);
                run.Pass(step);
            }
            run.Hash("pcm", new string('A', 64));
        });
        Assert.AreEqual("mismatch", changed.Status);
        Assert.AreEqual("mismatch", changed.Comparison);
        var aborted = await StandService.RunAtAsync(Audio, "", 1, null, new(true), temp.Root, scratch);
        Assert.AreEqual("cancelled", aborted.Status);
        Assert.AreEqual(4, StandJournal.ReadHistory(temp.Root).Count);
    }


    [TestMethod]
    public async Task InterruptedExportStripsForeignFieldsAndIgnoresUnverifiedInventory()
    {
        using var temp = new MusicProjectTests.Files();
        using (var journal = new StandJournal(temp.Root, Audio, [StandService.Cases.Single(c => c.Code == Audio)]))
        {
            await journal.InventoryAsync();
            journal.Record(Audio, "prepare", 1, "started", null, null, null);
            journal.Record(Audio, "prepare", 1, "metric", "progress.percent", 30, null);
        }
        var result = StandJournal.ReadHistory(temp.Root).Single();
        var folder = Path.Combine(temp.Root, result.RunId);
        File.WriteAllText(Path.Combine(folder, "environment.json"), "{\"extra\":\"PRIVATE\"}");
        var log = Path.Combine(folder, "events.jsonl");
        File.WriteAllText(log, File.ReadAllText(log).Replace("{\"seq\"", "{\"extra\":\"PRIVATE\",\"seq\""));
        var file = Path.Combine(temp.Root, result.FileName);
        await StandJournal.ExportAsync(temp.Root, result, file, default);
        using var zip = ZipFile.OpenRead(file);
        foreach (var entry in zip.Entries)
        {
            using var reader = new StreamReader(entry.Open());
            var contents = await reader.ReadToEndAsync();
            Assert.IsFalse(contents.Contains("PRIVATE", StringComparison.Ordinal));
            if (entry.Name == "events.jsonl") Assert.IsTrue(contents.Contains("progress.percent", StringComparison.Ordinal));
            if (entry.Name == "environment.json") Assert.IsTrue(contents.Contains("changed-after-interruption", StringComparison.Ordinal));
        }
        File.AppendAllText(Path.Combine(folder, "manifest.json"), " ");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            StandJournal.ExportAsync(temp.Root, result, file + ".zip", default));
    }

    [TestMethod]
    public async Task PartialHistoryIsNotAnErrorDiagnosis()
    {
        using var temp = new MusicProjectTests.Files();
        using (var journal = new StandJournal(temp.Root, Audio, [StandService.Cases.Single(c => c.Code == Audio)]))
        {
            journal.Record(Audio, "prepare", 1, "started", null, null, null);
            Assert.AreEqual(0, StandJournal.ReadHistory(temp.Root).Count);
        }
        var result = StandJournal.ReadHistory(temp.Root).Single();
        Assert.AreEqual("interrupted", result.Status);
        File.AppendAllText(Path.Combine(temp.Root, result.RunId, "events.jsonl"), "{\"seq\":");
        var file = Path.Combine(temp.Root, result.FileName);
        await StandJournal.ExportAsync(temp.Root, result, file, default);
        using var zip = ZipFile.OpenRead(file);
        using var json = JsonDocument.Parse(zip.GetEntry("result.json")!.Open());
        Assert.IsFalse(json.RootElement.GetProperty("complete").GetBoolean());
        Assert.AreEqual(JsonValueKind.Null, json.RootElement.GetProperty("firstErrorEvent").ValueKind);
    }
}
