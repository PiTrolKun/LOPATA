using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.Diagnostics;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ClipStandTests
{
    private static StandRun Run(string folder = "") =>
        new(new("CLIP-01@1", "clip", ["prepare", "render", "validate", "resume"]), folder, folder, 4);

    [TestMethod]
    public async Task SameSyntheticSceneAcrossRootsWithoutProjectOrCalibration()
    {
        using var a = new VideoPreparationTests.TestFiles();
        using var b = new VideoPreparationTests.TestFiles();
        async Task<(string Id, string Manifest)> Create(string folder, int connections)
        {
            var store = new SongClipStore(folder);
            var input = await ClipStandFixture.CreateAsync(store, folder, connections, default);
            var audio = store.Resolve(input.ProjectId, input.Song);
            var image = store.Resolve(input.ProjectId, input.Reference);
            var png = File.ReadAllBytes(image);
            Assert.AreEqual(512, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
            Assert.AreEqual(512, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
            Assert.AreEqual(560044L, new FileInfo(audio).Length);
            Assert.AreEqual(2, Directory.GetFiles(store.Folder(input.ProjectId), "*", SearchOption.AllDirectories).Length);
            var script = input.ApprovedScript!;
            var checkedPlan = await script.ValidateForArchiveAsync(input, store, default);
            var prepared = H3MontageRunner.PrepareRender(new(), input, checkedPlan, null, script.Analysis);
            Assert.IsTrue(prepared.Shots.Single().PerformerVisible);
            Assert.AreEqual(4.375, script.Analysis.DurationSeconds);
            Assert.AreEqual(1, prepared.Shots[0].ReferenceIndices.Single());
            var song = await H3MontageBinding.HashAsync(audio, default);
            var portrait = await H3MontageBinding.HashAsync(image, default);
            var plan = SongClipMontageProtocol.Hash(script.Plan);
            var manifest = ClipStand.Manifest(input, song, portrait, plan);
            Assert.AreNotEqual(manifest, ClipStand.Manifest(input, portrait, song, plan));
            var run = Run();
            run.Hash("audio", song);
            run.Hash("reference", portrait);
            run.Hash("plan", plan);
            run.Hash("manifest", manifest);
            Assert.IsTrue(StandRecipe.MatchesInputs("CLIP-01@1", run.Hashes));
            Console.WriteLine($"audio={song} reference={portrait} plan={plan} manifest={manifest}");
            return (input.ProjectId, manifest);
        }
        var first = await Create(a.Root, 1);
        var second = await Create(b.Root, 6);
        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreEqual(first.Manifest, second.Manifest);
    }

    [TestMethod]
    public async Task IsolatedVerificationCanReadAnInstalledCardButCannotOverwriteIt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var live = files.File("installed");
        var scratch = files.File("scratch");
        var source = new ManagedModelLibraryStore(live);
        source.Upsert(new() { ModelArtifactId = "clip.fixture", DisplayName = "installed", InstallDirectory = files.Root });
        var history = File.ReadAllText(Path.Combine(live, "events.jsonl"));
        using (ManagedModelLibraryStore.UseDiagnosticLibrary(scratch, live))
        {
            await Task.Yield();
            var store = new ManagedModelLibraryStore();
            Assert.AreEqual("installed", store.Load("clip.fixture")!.DisplayName);
            store.Upsert(new() { ModelArtifactId = "clip.fixture", DisplayName = "checked", InstallDirectory = files.Root });
            Assert.AreEqual("checked", new ManagedModelLibraryStore().Load("clip.fixture")!.DisplayName);
            Assert.AreEqual("installed", new ManagedModelLibraryStore(live).Load("clip.fixture")!.DisplayName);
        }
        Assert.AreEqual(history, File.ReadAllText(Path.Combine(live, "events.jsonl")));
        Assert.AreEqual("installed", source.Load("clip.fixture")!.DisplayName);
    }

    [TestMethod]
    public async Task RefusesOccupiedFolderAndDoesNotMutatePendingWork()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var folder = Directory.CreateDirectory(Path.Combine(files.Root, "CLIP-01"));
        var sentinel = Path.Combine(folder.FullName, "guard");
        File.WriteAllText(sentinel, "unchanged");
        var run = Run(files.Root);
        var failure = await Assert.ThrowsExactlyAsync<StandFailure>(() => ClipStand.RunAsync(run, default));
        Assert.IsTrue(failure.Unavailable);
        Assert.AreEqual("ClipInputs", failure.Code);
        Assert.AreEqual("unchanged", File.ReadAllText(sentinel));
        Assert.IsFalse(ClipStand.IsRunning);
        Assert.AreEqual(0, run.Passed);
    }

    [TestMethod]
    public async Task CancellationAndMissingModelsRootNeverStartPreparation()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var run = Run(files.Root);
        await Assert.ThrowsAsync<OperationCanceledException>(() => ClipStand.RunAsync(run, new(true)));
        Assert.IsNull(run.Step);
        var missing = new StandRun(new("CLIP-01@1", "clip", ["prepare"]), files.Root, "", 1);
        var failure = await Assert.ThrowsExactlyAsync<StandFailure>(() => ClipStand.RunAsync(missing, default));
        Assert.IsTrue(failure.Unavailable);
        Assert.AreEqual("ClipComponents", failure.Code);
        Assert.IsFalse(Directory.Exists(Path.Combine(files.Root, "CLIP-01")));
        Assert.IsFalse(ClipStand.IsRunning);
    }

    [TestMethod]
    public void NormalRenderRequiresBothPassesSolLipSyncRestoreAndBothPreviews()
    {
        var run = Run();
        var trace = new ClipStandEvidence(run);
        void Emit(object record) => trace.Observe(JsonSerializer.SerializeToElement(record));
        Emit(new { kind = "chunk-start", index = 1 });
        Emit(new { kind = "deno-pass", index = 1, offset = 0, steps = 10, width = 512, height = 288 });
        Emit(new { kind = "ultra-sol", index = 1, passIndex = 1, step = 9, tokens = 6500, solHeadsPerGroup = 2 });
        Emit(new { kind = "deno-pass", index = 1, offset = 10, steps = 3, width = 2048, height = 1152 });
        Emit(new { kind = "deno-lip-sync", index = 1, mode = "enhanced", step = 3 });
        Emit(new { kind = "chunk", index = 1 });
        Emit(new { kind = "complete" });
        Assert.AreEqual("ClipRoute", Assert.ThrowsExactly<StandFailure>(trace.ValidateRender).Code);
        Emit(new { kind = "vovr", phase = "saved", index = 1 });
        trace.Preview(new([1], SongClipPreviewKind.Deno, 1, 1, 1, 10));
        Assert.AreEqual("ClipPreview", Assert.ThrowsExactly<StandFailure>(trace.ValidateRender).Code);
        trace.Preview(new([1], SongClipPreviewKind.Deno, 1, 2, 1, 3));
        trace.ValidateRender();
        Assert.AreEqual(1L, run.Metrics["sol_events"]);
        Assert.AreEqual(1L, run.Metrics["sol.step9"]);
    }

    [TestMethod]
    public void ReportsRealMemoryEvidenceAndOmitsUnmeasuredValuesAndPrivateText()
    {
        var run = Run();
        var trace = new ClipStandEvidence(run);
        trace.Observe(JsonSerializer.SerializeToElement(new
        {
            kind = "worker-failure", failureType = "OutOfMemoryError", message = "private",
            exitCode = 0, scene = 1, step = 9, reserved = 123456, requested = (long?)null
        }));
        Assert.IsTrue(trace.OutOfMemory);
        Assert.AreEqual(0L, run.Metrics["fault.exitCode"]);
        Assert.AreEqual(123456L, run.Metrics["fault.bytes.reserved"]);
        Assert.IsFalse(run.Metrics.ContainsKey("fault.bytes.requested"));
        Assert.IsFalse(run.Metrics.ContainsKey("fault.message"));
        trace.BeginAttempt();
        Assert.IsFalse(trace.OutOfMemory);
        Assert.AreEqual(1L, run.Metrics["fault.oom"]);
    }

    [TestMethod]
    public async Task ReplayRequiresNewVerificationAndForbidsRecomputation()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var log = Path.Combine(files.Root, "progress.jsonl");
        File.WriteAllText(log, "@motion {\"kind\":\"chunk-start\",\"index\":1}\n");
        var position = new FileInfo(log).Length;
        File.AppendAllText(log, "@motion {\"kind\":\"cached\",\"index\":1}\n");
        var trace = new ClipStandEvidence(Run());
        await trace.ReadAsync(log, position);
        Assert.AreEqual("ClipResume", Assert.ThrowsExactly<StandFailure>(trace.ValidateResume).Code);
        trace.Observe(JsonSerializer.SerializeToElement(new { kind = "verified" }));
        trace.ValidateResume();
        trace.Observe(JsonSerializer.SerializeToElement(new { kind = "chunk-start", index = 1 }));
        Assert.AreEqual("ClipResume", Assert.ThrowsExactly<StandFailure>(trace.ValidateResume).Code);
    }
}
