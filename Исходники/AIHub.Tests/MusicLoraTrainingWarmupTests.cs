using AIHub.Services;

namespace AIHub.Tests;

[TestClass]
public sealed class MusicLoraTrainingWarmupTests
{
    [TestMethod]
    public void TimeoutStartsAtWarmup()
    {
        var warmup = new MusicLoraTrainingSession.CudaWarmupDeadline();
        warmup.ObserveStage("weights", TimeSpan.FromSeconds(0));
        Assert.IsFalse(warmup.HasTimedOut(TimeSpan.FromMinutes(3)));

        warmup.ObserveStage("cuda_warmup", TimeSpan.FromSeconds(180));
        Assert.IsFalse(warmup.HasTimedOut(TimeSpan.FromSeconds(224)));
        Assert.IsTrue(warmup.HasTimedOut(TimeSpan.FromSeconds(225)));
    }

    [TestMethod]
    public void ReadinessDisablesTimeoutAndStartupRetry()
    {
        var warmup = new MusicLoraTrainingSession.CudaWarmupDeadline();
        warmup.ObserveStage("cuda_warmup", TimeSpan.FromSeconds(180));
        warmup.ObserveStage("cuda_warmup_ready", TimeSpan.FromSeconds(200));
        Assert.IsFalse(warmup.HasTimedOut(TimeSpan.FromMinutes(6)));
        warmup.ObserveStage("cuda_warmup_retryable", TimeSpan.FromMinutes(6));
        Assert.IsFalse(warmup.TransientFailure);
    }

    [TestMethod]
    public void TemporaryInitializationFailureAllowsOnlyTwoRestarts()
    {
        var warmup = new MusicLoraTrainingSession.CudaWarmupDeadline();
        warmup.ObserveStage("cuda_warmup", TimeSpan.FromSeconds(180));
        warmup.ObserveStage("cuda_warmup_retryable", TimeSpan.FromSeconds(182));
        Assert.IsTrue(warmup.TransientFailure);

        var worker = new MusicLoraTrainingSession.WorkerOutcome(1, null, null, false, warmup.TransientFailure);
        Assert.IsTrue(worker.CanRetryWarmup(1));
        Assert.IsTrue(worker.CanRetryWarmup(2));
        Assert.IsFalse(worker.CanRetryWarmup(3));
    }

    [TestMethod]
    public void RealResourceViolationAndUnclassifiedExitDoNotRestart()
    {
        var timeout = new MusicLoraTrainingSession.WorkerOutcome(1, null, null, true, false);
        Assert.IsTrue(timeout.CanRetryWarmup(1));
        Assert.IsFalse((timeout with { Guard = "VRAM budget exceeded" }).CanRetryWarmup(1));
        Assert.IsFalse((timeout with { WarmupTimedOut = false }).CanRetryWarmup(1));
        var transient = timeout with { WarmupTimedOut = false, TransientWarmupFailure = true };
        Assert.IsFalse((transient with { ExitCode = 0 }).CanRetryWarmup(1));
    }
}
