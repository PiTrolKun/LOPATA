using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class H3WorkerMemoryTests
{
    private const string Message = "CUDA out of memory. Tried to allocate 1.18 GiB. " +
        "GPU 0 has a total capacity of 8.00 GiB of which 0 bytes is free. " +
        "Of the allocated memory 6.67 GiB is allocated by PyTorch, " +
        "and 1.32 GiB is reserved by PyTorch but unallocated. private content";

    private static void Send(H3WorkerTrace trace, string kind, object data) =>
        trace.Observe(kind, JsonSerializer.SerializeToElement(data));

    private static H3WorkerTrace Start(bool retry = false, int index = 1)
    {
        var trace = new H3WorkerTrace();
        Send(trace, "plan", new { generationMode = "montage", total = 65 });
        Send(trace, "ultra-vram", new { totalMiB = 8192, rows = retry ? 2048 : 4096, retry });
        if (index == 2) Send(trace, "cached", new { index = 1, total = 65 });
        Send(trace, "chunk-start", new { index, total = 65 });
        Send(trace, "deno-pass", new { index, offset = 0, width = 512, height = 288, steps = 10 });
        Send(trace, "progress", new { index, step = 9, steps = 10 });
        return trace;
    }

    [TestMethod]
    public void ExitZeroRetainsFirstSolFailureAndSeparatesProgressFromEvaluation()
    {
        var trace = Start();
        Send(trace, "ultra-sol", new { index = 1, passIndex = 1, step = 8, block = 0, tokens = 45000, free = 5000L });
        Send(trace, "ultra-oom", new
        {
            type = "OutOfMemoryError", message = Message, requested = 1267015351L, evaluation = 10,
            allocated = 7000000000L, reserved = 8100000000L, free = 0L, peak = 7500000000L, limit = 8589934592L,
            tokens = 45000, block = 37, solHeadsPerGroup = 14, retryPossible = true, privateField = "private content"
        });
        Send(trace, "error", new { type = "RuntimeError", message = "secondary" });
        Send(trace, "progress", new { index = 3, step = 1 });
        var report = trace.Failure(100, 0, false);
        Assert.DoesNotContain("private content", report);
        using var document = JsonDocument.Parse(report);
        var row = document.RootElement;
        Assert.AreEqual("OutOfMemoryError", trace.ErrorType);
        Assert.AreEqual(Message, trace.ErrorMessage);
        Assert.AreEqual(0, row.GetProperty("exitCode").GetInt32());
        Assert.AreEqual("render", row.GetProperty("stage").GetString());
        Assert.AreEqual(1, row.GetProperty("scene").GetInt32());
        Assert.AreEqual(9, row.GetProperty("step").GetInt32());
        Assert.AreEqual(10, row.GetProperty("failedSol").GetProperty("evaluation").GetInt32());
        Assert.AreEqual(37, row.GetProperty("failedSol").GetProperty("block").GetInt32());
        Assert.AreEqual(14, row.GetProperty("failedSol").GetProperty("solHeadsPerGroup").GetInt32());
        Assert.AreEqual(5000L, row.GetProperty("beforeSol").GetProperty("free").GetInt64());
        Assert.AreEqual(0L, row.GetProperty("free").GetInt64());
        Assert.AreEqual(1267015351L, row.GetProperty("requested").GetInt64());
        Assert.AreEqual(8100000000L, row.GetProperty("reserved").GetInt64());
        Assert.AreEqual(7500000000L, row.GetProperty("peak").GetInt64());
        Assert.AreEqual(4096, row.GetProperty("rows").GetInt32());
        Assert.IsFalse(row.GetProperty("retryRows").GetBoolean());
        Assert.AreEqual("bytes", row.GetProperty("memoryUnit").GetString());
        Assert.DoesNotContain("requested", row.GetProperty("approximateBytes").GetRawText());
    }

    [TestMethod]
    public void LegacyErrorUsesOnlyKnownAmountsAndDistinguishesCapacityFromBudget()
    {
        var trace = Start();
        Send(trace, "error", new { type = "OutOfMemoryError", message = Message, peak = -5 });
        using var document = JsonDocument.Parse(trace.Failure(101, 0, false));
        var row = document.RootElement;
        Assert.AreEqual("1.18 GiB", row.GetProperty("reportedText").GetProperty("requested").GetString());
        Assert.AreEqual((long)Math.Round(1.18 * (1L << 30)), row.GetProperty("requested").GetInt64());
        Assert.AreEqual((long)Math.Round(6.67 * (1L << 30)), row.GetProperty("allocated").GetInt64());
        Assert.AreEqual((long)Math.Round(1.32 * (1L << 30)), row.GetProperty("reservedUnused").GetInt64());
        Assert.AreEqual(8L << 30, row.GetProperty("capacity").GetInt64());
        Assert.AreEqual(0L, row.GetProperty("free").GetInt64());
        Assert.AreEqual(JsonValueKind.Null, row.GetProperty("reserved").ValueKind);
        Assert.AreEqual(JsonValueKind.Null, row.GetProperty("limit").ValueKind);
        Assert.AreEqual("not-reported", row.GetProperty("missingMemory").GetProperty("limit").GetString());
        Assert.AreEqual("invalid-value", row.GetProperty("missingMemory").GetProperty("peak").GetString());
        Assert.Contains("requested", row.GetProperty("approximateBytes").GetRawText());
        Assert.DoesNotContain("private content", row.GetRawText());
    }

    [TestMethod]
    public void MemoryRepeatPersistsOnceAndFirstSceneMessageRequiresUncommittedMontage()
    {
        using var first = SongClipRecovery.Open(H3MusicRunner.Kind, null)!;
        var trace = Start();
        Send(trace, "error", new { type = "OutOfMemoryError", message = Message });
        first.WorkerFailure(trace.Failure(100, 0, false));
        first.Fault(trace.ErrorType);
        Assert.IsTrue(first.Fail(new IOException()));
        using var second = SongClipRecovery.Open(H3MusicRunner.Kind, first.Records)!;
        second.Started();
        Assert.IsTrue(second.RetryWithSmallerRows);
        trace = Start(retry: true);
        Send(trace, "error", new { type = "OutOfMemoryError", message = Message });
        second.WorkerFailure(trace.Failure(200, 0, false));
        second.Fault(trace.ErrorType);
        var error = new IOException();
        Assert.IsFalse(second.Fail(error));
        Assert.IsNull(second.Pending);
        Assert.AreEqual(0, second.Records.Single().Saved);
        Assert.Contains("FirstSceneRestart", SongClipRecovery.Failure(error, key => key)!);
        Assert.DoesNotContain("private content", second.Detail);
    }

    [TestMethod]
    [TestCategory("InstalledRuntime")]
    [DataRow("recover", 2)]
    [DataRow("pressure", 2)]
    [DataRow("minimum", 1)]
    public async Task ZeroExitFirstSolFailureOwnsOneStrictlySmallerWorkerOrStops(string mode, int attempts)
    {
        var python = Environment.GetEnvironmentVariable("LOPATA_MONTAGE_STARTUP_PYTHON");
        if (python is null) { Assert.Inconclusive("Explicit installed Python path required."); return; }
        using var files = new VideoPreparationTests.TestFiles();
        var worker = files.File("sol_fixture.py");
        await File.WriteAllTextAsync(worker, """
            import json, os, sys
            from pathlib import Path
            root = Path(__file__).parent
            mode = sys.argv[1]
            def emit(kind, **fields):
                print("@motion " + json.dumps(dict(kind=kind, **fields)), flush=True)
            retry = os.environ["LOPATA_H3_RETRY_ROWS"]
            target = os.environ.get("LOPATA_H3_RETRY_SOL", "")
            with (root / "calls").open("a") as log:
                print(str(os.getpid()), retry, target, sep="|", file=log)
            emit("plan", generationMode="montage", total=65)
            emit("ultra-vram", totalMiB=8192, rows=4096 if retry=="0" else 2048, retry=retry=="1")
            emit("chunk-start", index=1, total=65)
            emit("deno-pass", index=1, offset=0, steps=10)
            if retry == "0":
                emit("ultra-oom", type="OutOfMemoryError", message="CUDA out of memory", index=1,
                     passIndex=1, tokens=50304, solHeadsPerGroup=14 if mode=="minimum" else 56,
                     retryHeadsPerGroup=14, retryPossible=True, hostRequired=3000000000, hostFree=4000000000)
            elif mode == "pressure":
                emit("ultra-sol-blocked", index=1, passIndex=1, tokens=50304,
                     type="SolRetryUnavailable", retryBlocker="host-pressure")
            else:
                (root / "worker-result.json").write_text("{}")
            """);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var controller = new BackgroundOperationController(new BackgroundOperationStore(files.File("state.json")));
        var state = new BackgroundOperationState
        {
            Kind = H3MusicRunner.Kind, Project = Guid.NewGuid().ToString("N"), Title = "SOL",
            Private = true, Input = JsonSerializer.SerializeToElement(new { mode })
        };
        var work = controller.RunAsync(state, async token =>
        {
            await H3MusicRunner.RunWorkerOnceAsync(python, files.File("request.json"), files.Root,
                (_, _) => { }, token, true, false, false, SongClipUltraImprovements.Worker, null,
                [worker, mode], null, false);
            return true;
        }, () => Task.CompletedTask, timeout.Token, notifyOnCompletion: false);
        if (mode == "recover") Assert.IsTrue(await work);
        else
        {
            var failure = await Assert.ThrowsAsync<IOException>(() => work);
            Assert.Contains("FirstSceneRestart", SongClipRecovery.Failure(failure, key => key)!);
        }
        var calls = File.ReadAllLines(files.File("calls"));
        Assert.AreEqual(attempts, calls.Length);
        Assert.EndsWith("|0|", calls[0]);
        if (attempts == 2) Assert.EndsWith("|1|1:50304", calls[1]);
    }

    [TestMethod]
    [DataRow(56, 4000000000L, true)]
    [DataRow(28, 3000000000L, true)]
    [DataRow(14, 4000000000L, false)]
    [DataRow(56, 2999999999L, false)]
    [DataRow(28, 0L, false)]
    public void FirstSolRetryRequiresSmallerGroupAndHostSpaceAcrossRestart(int heads, long hostFree, bool expected)
    {
        using var recovery = SongClipRecovery.Open(H3MusicRunner.Kind, null)!;
        var trace = Start(index: 2);
        Send(trace, "ultra-oom", new
        {
            index = 2, passIndex = 1, tokens = 50304, type = "OutOfMemoryError", message = Message,
            solHeadsPerGroup = heads, hostFree, hostRequired = 3000000000L, retryPossible = true,
            retryHeadsPerGroup = 14, retryBlocker = "private content"
        });
        var report = trace.Failure(10, 0, false);
        Assert.DoesNotContain("private content", report);
        using var parsed = JsonDocument.Parse(report);
        Assert.AreEqual(expected, parsed.RootElement.GetProperty("retryPossible").GetBoolean());
        recovery.WorkerFailure(report);
        recovery.Fault(trace.ErrorType);
        Assert.AreEqual(expected, recovery.Fail(new IOException()));
        var saved = JsonSerializer.Deserialize<AIHub.Models.SongClipRepeat[]>(JsonSerializer.Serialize(recovery.Records));
        using var resumed = SongClipRecovery.Open(H3MusicRunner.Kind, saved)!;
        resumed.Started();
        Assert.AreEqual(expected ? "2:50304" : null, resumed.FirstSolTarget);
        if (!expected) return;
        var blocked = Start(retry: true, index: 2);
        Send(blocked, "ultra-sol-blocked", new
        {
            type = "SolRetryUnavailable", retryBlocker = "host-pressure", index = 2, passIndex = 1,
            tokens = 50304, hostRequired = 3000000000L, hostFree = 100L
        });
        Send(blocked, "error", new { type = "RuntimeError", message = "secondary" });
        Assert.AreEqual("SolRetryUnavailable", blocked.ErrorType);
        resumed.WorkerFailure(blocked.Failure(11, 1, false));
        resumed.Fault(blocked.ErrorType);
        Assert.IsFalse(resumed.Fail(new IOException()));
        Assert.AreEqual("Memory", resumed.Records.Single().Reason);
        Assert.Contains("host-pressure", resumed.Detail);
    }

    [TestMethod]
    public void LaterPassOomDoesNotUseALastFirstPassSolEvent()
    {
        using var recovery = SongClipRecovery.Open(H3MusicRunner.Kind, null)!;
        var trace = Start();
        Send(trace, "ultra-sol", new { index = 1, passIndex = 1, tokens = 50304, solHeadsPerGroup = 14 });
        Send(trace, "deno-pass", new { index = 1, offset = 10, steps = 3 });
        Send(trace, "error", new { type = "OutOfMemoryError", message = Message });
        recovery.WorkerFailure(trace.Failure(101, 0, false));
        recovery.Fault(trace.ErrorType);
        Assert.IsTrue(recovery.Fail(new IOException()));
        Assert.IsTrue(recovery.RetryWithSmallerRows);
        Assert.IsNull(recovery.FirstSolTarget);
    }

    [TestMethod]
    [DataRow(true, true)]
    [DataRow(false, false)]
    public void NoIdenticalMemoryRetryAndNoFalseFirstSceneRestart(bool retry, bool retryPossible)
    {
        using var recovery = SongClipRecovery.Open(H3MusicRunner.Kind, null)!;
        var trace = Start(retry, index: 2);
        Send(trace, "ultra-oom", new { type = "OutOfMemoryError", message = Message, retryPossible });
        recovery.WorkerFailure(trace.Failure(102, 0, false));
        recovery.Fault(trace.ErrorType);
        var error = new IOException();
        Assert.IsFalse(recovery.Fail(error));
        Assert.AreEqual(1, recovery.Records.Single().Saved);
        var description = SongClipRecovery.Failure(error, key => key)!;
        Assert.DoesNotContain("FirstSceneRestart", description);
        Assert.DoesNotContain("Recovery.Second", description);
        Assert.IsFalse(recovery.IsFailure(error, new CancellationToken(canceled: true)));
    }
}
