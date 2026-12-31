using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class H3WorkerStabilityTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow(0)]
    [DataRow(1)]
    public async Task OutOfMemoryRestartsOnlyTheWorkerWithOffload(int exitCode)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var messages = new List<string>();
        await Run(Python(), files, "recover", messages.Add, exitCode);
        Assert.AreEqual(1, messages.Count(message => message == "SongClip.RenderRetrying"));
        Assert.AreEqual("01", File.ReadAllText(files.File("calls")));
        Assert.AreEqual("done", File.ReadAllText(files.File("worker-result.json")));
        var line = File.ReadLines(files.File("progress.jsonl")).Single(l => l.Contains("worker-failure", StringComparison.Ordinal));
        using var entry = JsonDocument.Parse(line["@motion ".Length..]);
        var failure = entry.RootElement;
        Assert.AreEqual(exitCode, failure.GetProperty("exitCode").GetInt32());
        Assert.AreEqual(exitCode == 0 ? 8 : 20, failure.GetProperty("scene").GetInt32());
        Assert.AreEqual(12, failure.GetProperty("offset").GetInt32());
        Assert.AreEqual(1, failure.GetProperty("step").GetInt32());
        Assert.AreEqual(3, failure.GetProperty("steps").GetInt32());
        Assert.AreEqual("OutOfMemoryError", failure.GetProperty("failureType").GetString());
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task RepeatedOutOfMemoryFailsEvenWithAnOldReceiptAndZeroExit()
    {
        using var files = new VideoPreparationTests.TestFiles();
        File.WriteAllText(files.File("worker-result.json"), "old");
        var python = Python();
        var error = await Assert.ThrowsAsync<IOException>(() => Run(python, files, "oom"));
        Assert.AreEqual("SongClip.CudaOutOfMemoryError", error.Message);
        StringAssert.Contains(error.InnerException!.Message, "CUDA out of memory.");
        Assert.AreEqual("01", File.ReadAllText(files.File("calls")));
        Assert.AreEqual("old", File.ReadAllText(files.File("worker-result.json")));
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow("verify")]
    [DataRow("analyze")]
    [DataRow("finish")]
    [DataRow("other")]
    [DataRow("empty")]
    public async Task NonRenderingOrUnclassifiedErrorDoesNotRetry(string mode)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var python = Python();
        await Assert.ThrowsAsync<IOException>(() => Run(python, files, mode));
        Assert.AreEqual("0", File.ReadAllText(files.File("calls")));
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task CancellationBetweenFailureAndRetryPreventsAnotherProcess()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var cancel = new CancellationTokenSource();
        var python = Python();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Run(python, files, "oom", message =>
        {
            if (message == "SongClip.RenderRetrying") cancel.Cancel();
        }, token: cancel.Token));
        Assert.AreEqual("0", File.ReadAllText(files.File("calls")));
    }

    [TestMethod]
    [DataRow((string?)null)]
    [DataRow(SongClipDeno.Worker)]
    [DataRow(SongClipDeno.AcceleratedWorker)]
    [DataRow(SongClipDeno.TurboWorker)]
    [DataRow(SongClipDeno.SceneTurboWorker)]
    [DataRow(SongClipDenoCodecOpsd.Worker)]
    public void SuccessfulRenderRequiresItsOwnReceipt(string? worker)
    {
        using var files = new VideoPreparationTests.TestFiles();
        File.WriteAllText(files.File("montage-analysis.json"), "{}");
        Assert.Throws<InvalidDataException>(() => H3MusicRunner.RequireWorkerResult(files.Root, worker, false));
        File.WriteAllText(files.File("worker-result.json"), "{}");
        H3MusicRunner.RequireWorkerResult(files.Root, worker, false);
    }

    [TestMethod]
    public void AnalysisRequiresItsOwnReceipt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        File.WriteAllText(files.File("worker-result.json"), "{}");
        Assert.Throws<InvalidDataException>(() => H3MusicRunner.RequireWorkerResult(files.Root, null, true));
        File.WriteAllText(files.File("montage-analysis.json"), "{}");
        H3MusicRunner.RequireWorkerResult(files.Root, null, true);
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ShippedLauncherReachesRealDenoValidationBeforeAnyGpuWork(bool preview)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var policy = ComponentAudit.UseTestStore(files.File("audit"), true);
        using var storage = ManagedWorkStorage.Use(new(files.Root, () => new()));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var request = files.File("проба H3.json");
        File.WriteAllText(request, "{}");
        var python = Python();
        var error = await Assert.ThrowsAsync<IOException>(() => H3MusicRunner.RunWorkerAsync(
            python, request, files.Root, (_, _) => { }, deadline.Token,
            montage: true, worker: SongClipDeno.Worker, preview: preview ? _ => { } : null));
        StringAssert.Contains(error.Message, "montage mode or audited source revision");
        var trace = File.ReadAllText(files.File("stderr.log"));
        StringAssert.Contains(trace, preview ? "song_clip_deno_preview.py" : SongClipDeno.Worker);
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow("ready", "0")]
    [DataRow("recover", "00")]
    [DataRow("missing", "00")]
    [DataRow("broken", "00")]
    [DataRow("restore", "0")]
    public async Task CachedMontageLoadsLibrariesWithoutStartingTheRenderer(string mode, string expectedCalls)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new(files.Root, () => new()));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var worker = files.File("assembly.py");
        var libraries = files.File("Библиотеки H3");
        Directory.CreateDirectory(libraries);
        var module = Path.Combine(libraries, "assembly_probe.py");
        if (mode == "ready") File.WriteAllText(module, "frames = 49");
        if (mode == "broken") File.WriteAllText(module, "raise ImportError('DLL load failed')");
        File.WriteAllText(worker, """
            import os, sys
            from pathlib import Path
            root = Path(__file__).parent
            with (root / 'calls').open('a') as log:
                log.write(os.environ['LOPATA_H3_RETRY_OFFLOAD'])
            print('@motion {"kind":"cached","index":49,"total":49}')
            print('@motion {"kind":"stage","stage":"montage-assembly"}')
            if sys.argv[-1] == 'restore':
                print('@motion {"kind":"stage","stage":"ultra-restore"}')
            try:
                import assembly_probe
            except ImportError as error:
                import json
                print('@motion ' + json.dumps(dict(kind='error', type=type(error).__name__, message=str(error))))
                sys.exit(1)
            assert sys.flags.isolated and 'LOPATA_PYTHON_FALLBACK_LIBRARIES' not in os.environ
            (root / 'worker-result.json').write_text(str(assembly_probe.frames))
            """);
        var messages = new List<string>();
        var python = Python();
        Task RunAssembly() => H3MusicRunner.RunWorkerAsync(python, mode, files.Root, (_, message) =>
        {
            messages.Add(message);
            if (mode == "recover" && message == "SongClip.MontageLibraryRetrying")
                File.WriteAllText(module, "frames = 49");
        }, deadline.Token, montage: true, worker: worker, montageLibraries: libraries);

        if (mode is "ready" or "recover")
        {
            await RunAssembly();
            Assert.AreEqual("49", File.ReadAllText(files.File("worker-result.json")));
        }
        else
        {
            var failure = await Assert.ThrowsAsync<IOException>(RunAssembly);
            if (mode != "restore") Assert.AreEqual("SongClip.MontageLibraryUnavailable", failure.Message);
            Assert.IsFalse(File.Exists(files.File("worker-result.json")));
        }
        Assert.AreEqual(expectedCalls, File.ReadAllText(files.File("calls")));
        Assert.AreEqual(expectedCalls.Length - 1, messages.Count(m => m == "SongClip.MontageLibraryRetrying"));
        if (expectedCalls.Length == 2)
        {
            var line = File.ReadLines(files.File("progress.jsonl")).First(l => l.Contains("worker-failure"));
            using var entry = JsonDocument.Parse(line["@motion ".Length..]);
            Assert.AreEqual("montage-assembly", entry.RootElement.GetProperty("stage").GetString());
            Assert.AreEqual(JsonValueKind.Null, entry.RootElement.GetProperty("scene").ValueKind);
        }
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow("recover", 2)]
    [DataRow("repeat", 2)]
    [DataRow("different-second", 2)]
    [DataRow("cancel", 1)]
    [DataRow("other-stage", 1)]
    [DataRow("other-error", 1)]
    [DataRow("other-library", 1)]
    [DataRow("render", 1)]
    public async Task BeatStartupRetriesOnlyOneMatchingNumbaFailure(string mode, int attempts)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new(files.Root, () => new()));
        using var policy = ComponentAudit.UseTestStore(files.File("audit"), true);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var worker = files.File("beats.py");
        File.WriteAllText(worker, """
            import json, os, sys
            from pathlib import Path
            root = Path(__file__).parent
            mode = sys.argv[-1]
            assert os.environ["LOPATA_H3_RETRY_OFFLOAD"] == "0"
            second = (root / "calls").exists()
            with (root / "calls").open("a") as calls:
                print(os.getpid(), file=calls)
            stage = "montage-assembly" if mode == "other-stage" else "montage-analysis"
            print("@motion " + json.dumps(dict(kind="stage", stage=stage)))
            if second and mode == "recover":
                assert sys.argv[1] == "--analyze"
                (root / "montage-analysis.json").write_text("{}")
                sys.exit(0)
            if mode != "other-library":
                print(r'  File "C:\Lib\numba\core\typing\templates.py", line 368, in apply', file=sys.stderr)
            msg = "'tuple_iterator' object is not callable"
            if mode == "other-error" or (mode == "different-second" and second):
                msg = "unrelated error"
            print("@motion " + json.dumps(dict(kind="error", type="TypeError", message=msg)))
            sys.exit(1)
            """);
        var retries = 0;
        var python = Python();
        Task Analyze() => H3MusicRunner.RunWorkerAsync(python, mode, files.Root, (_, message) =>
        {
            if (message != "SongClip.BeatAnalysisRetrying") return;
            retries++;
            if (mode == "cancel") deadline.Cancel();
        }, deadline.Token, montage: true, analyze: mode != "render", worker: worker);

        if (mode == "recover")
        {
            await Analyze();
            Assert.IsTrue(File.Exists(files.File("montage-analysis.json")));
        }
        else if (mode == "cancel") await Assert.ThrowsAsync<OperationCanceledException>(Analyze);
        else
        {
            var failure = await Assert.ThrowsAsync<IOException>(Analyze);
            if (mode == "repeat") Assert.AreEqual("SongClip.BeatAnalysisFailed", failure.Message);
            else StringAssert.Contains(failure.Message, mode is "other-error" or "different-second"
                ? "unrelated error" : "tuple_iterator");
        }
        Assert.AreEqual(attempts, File.ReadAllLines(files.File("calls")).Length);
        Assert.AreEqual(mode == "cancel" ? 1 : attempts - 1, retries);
        if (mode == "repeat")
        {
            var failures = File.ReadLines(files.File("progress.jsonl")).Where(l => l.Contains("worker-failure")).ToArray();
            Assert.AreEqual(2, failures.Length);
            Assert.IsTrue(failures.All(l => l.Contains("\"stage\":\"montage-analysis\"")));
        }
    }

    private static string Python()
    {
        var manager = new ComponentManager();
        var python = new[] { HardwareRuntimeCatalog.PythonCpuId, HardwareRuntimeCatalog.PythonCudaId,
                HardwareRuntimeCatalog.PythonCuda128Id, HardwareRuntimeCatalog.PythonXpuId, HardwareRuntimeCatalog.PythonRocmId }
            .Select(ComponentCatalog.Find).OfType<ComponentCatalogEntry>()
            .Select(component => Path.Combine(manager.GetInstallDirectory(component), "python.exe"))
            .FirstOrDefault(File.Exists);
        if (python is null) Assert.Inconclusive("Requires any installed LOPATA Python runtime.");
        return python;
    }

    // Keep the real process launch, stdout protocol and retry boundary. No H3 import or GPU access.
    private static async Task Run(string python, VideoPreparationTests.TestFiles files, string mode, Action<string>? report = null,
        int exitCode = 0, CancellationToken token = default)
    {
        using var storage = ManagedWorkStorage.Use(new(files.Root, () => new()));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var worker = files.File("stub.py");
        File.WriteAllText(worker, """
            import os, sys
            from pathlib import Path
            directory = Path(__file__).parent
            mode, code = sys.argv[-1].split(':')
            offload = os.environ['LOPATA_H3_RETRY_OFFLOAD']
            with (directory / 'calls').open('a') as log:
                log.write(offload)
            scene = 8 if code == '0' else 20
            print('@motion {"kind":"chunk-start","index":%d}' % scene)
            print('@motion {"kind":"deno-pass","index":%d,"offset":12,"steps":3,"width":1024,"height":576}' % scene)
            print('@motion {"kind":"progress","index":%d,"total":48,"step":1,"steps":3}' % scene)
            if mode == 'recover' and offload == '1':
                (directory / 'worker-result.json').write_text('done')
                sys.exit(0)
            if mode == 'other':
                print('@motion {"kind":"error","type":"ValueError","message":"Bad request"}')
            elif mode == 'empty':
                print('@motion {"kind":"error"}')
            else:
                print('@motion {"kind":"error","type":"OutOfMemoryError","message":"CUDA out of memory."}')
            sys.exit(int(code))
            """);
        await H3MusicRunner.RunWorkerAsync(python, $"{mode}:{exitCode}", files.Root, (_, message) => report?.Invoke(message),
            deadline.Token, montage: true, analyze: mode == "analyze", verify: mode == "verify", worker: worker,
            action: mode == "finish" ? "--finish" : null);
    }
}
