using System.Text.Json;
using AIHub.Services.SongClip;
using Lopata.Inspector;

namespace AIHub.Tests;

[TestClass]
public sealed class H3DenoProgressTests
{
    private sealed class Clock : TimeProvider
    {
        private long _ticks;
        private Action? _alarm;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _ticks;
        public void Advance(int minutes) => _ticks += TimeSpan.FromMinutes(minutes).Ticks;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _alarm = () => { _ticks += dueTime.Ticks; callback(state); };
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        public void Fire() => (_alarm ?? throw new InvalidOperationException())();
    }

    private static double? Send(H3DenoProgress tracker, string kind, object data) =>
        tracker.Observe(kind, JsonSerializer.SerializeToElement(data));

    private static void Start(H3DenoProgress tracker)
    {
        Send(tracker, "chunk-start", new { index = 2, total = 27 });
        Send(tracker, "deno-pass", new { index = 2, offset = 0, steps = 8, width = 512, height = 288 });
    }

    [TestMethod]
    public void UltraAllocatesTwoPassesAndIncludesAllBlockMilestones()
    {
        var updates = new List<(string Stage, InspectorDenoProgress Position, int Width, int Height)>();
        var tracker = new H3DenoProgress(true, (s, p, w, h) => updates.Add((s, p, w, h)));
        Start(tracker);
        var half = Send(tracker, "progress", new { index = 2, step = 8, steps = 8 });
        Assert.AreEqual(0, Send(tracker, "progress", new { index = 2, step = 8, steps = 8 }));
        var second = Send(tracker, "deno-pass", new { index = 2, offset = 8, steps = 3, width = 2048, height = 1152 });
        Assert.AreEqual(half, second);
        var firstBlock = Send(tracker, "deno-block", new { index = 2, passIndex = 2, step = 1, blocksDone = 5, blocksTotal = 50 });
        var lastBlock = Send(tracker, "deno-block", new { index = 2, passIndex = 2, step = 1, blocksDone = 50, blocksTotal = 50 });
        Assert.IsTrue(half < firstBlock && firstBlock < lastBlock);
        Assert.AreEqual(("generating", new InspectorDenoProgress(2, 2, 1, 3, 50, 50), 2048, 1152), updates[^1]);
        Assert.AreEqual(lastBlock, Send(tracker, "progress", new { index = 2, step = 1, steps = 3 }));
        var end = Send(tracker, "progress", new { index = 2, step = 3, steps = 3 });
        Assert.AreEqual(.08 + .77 * 2 / 27, end!.Value, 1e-10);
        Send(tracker, "deno-accelerated", new { index = 2 });
        Assert.AreEqual("image_decoding", updates[^1].Stage);
        Send(tracker, "chunk", new { index = 2 });
        Assert.AreEqual("output_write", updates[^1].Stage);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IdleTimerDoesNotRequireAnotherLineAndDoesNotInterruptPause(bool paused)
    {
        var clock = new Clock();
        using var cancel = new CancellationTokenSource();
        var tracker = new H3DenoProgress(true, (_, _, _, _) => { }, clock);
        Start(tracker);
        var read = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var warning = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = tracker.ReadAsync(read.Task, text => { warning.SetResult(text); return Task.CompletedTask; }, cancel.Token);
        if (paused) cancel.Cancel();
        clock.Fire();
        if (!paused) await warning.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.IsFalse(waiting.IsCompleted);
        read.SetResult("next line");
        Assert.AreEqual("next line", await waiting);
        Assert.AreEqual(!paused, warning.Task.IsCompleted);
    }

    [TestMethod]
    public async Task SilentReadWarnsOnceAndKeepsSameReadUntilRealProgress()
    {
        var clock = new Clock();
        var updates = new List<InspectorDenoProgress>();
        var tracker = new H3DenoProgress(false, (_, p, _, _) => updates.Add(p), clock);
        var notices = new List<string>();
        Task Warn(string text) { notices.Add(text); return Task.CompletedTask; }
        Start(tracker);
        clock.Advance(4);
        var block = new { index = 2, passIndex = 1, step = 1, blocksDone = 5, blocksTotal = 50 };
        Assert.IsNull(Send(tracker, "deno-block", block)); // Other Deno profiles keep their original fraction.
        clock.Advance(4);
        await tracker.ReadAsync(Task.FromResult<string?>("unrelated log"), Warn, default);
        Assert.IsEmpty(notices);
        Send(tracker, "deno-block", block);
        Send(tracker, "deno-block", block with { blocksDone = 3 });
        Send(tracker, "deno-block", block with { index = 1 });
        clock.Advance(1);
        var read = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var waiting = tracker.ReadAsync(read.Task, Warn, default);
        Assert.IsFalse(waiting.IsCompleted);
        Assert.AreEqual(300, updates[^1].IdleSeconds);
        using var entry = JsonDocument.Parse(notices.Single());
        Assert.AreEqual("deno-delay", entry.RootElement.GetProperty("kind").GetString());
        Assert.AreEqual(5, entry.RootElement.GetProperty("blocksDone").GetInt32());
        read.SetResult("next line");
        Assert.AreEqual("next line", await waiting);
        clock.Advance(10);
        await tracker.ReadAsync(Task.FromResult<string?>("more logs"), Warn, default);
        Assert.HasCount(1, notices);
        Send(tracker, "deno-block", block with { blocksDone = 10 });
        Assert.AreEqual(0, updates[^1].IdleSeconds);
        clock.Advance(5);
        await tracker.ReadAsync(Task.FromResult<string?>("pausing"), Warn, new CancellationToken(true));
        await tracker.ReadAsync(Task.FromResult<string?>(null), Warn, default);
        Send(tracker, "progress", new { index = 2, step = 8, steps = 8 });
        clock.Advance(6);
        await tracker.ReadAsync(Task.FromResult<string?>("between passes"), Warn, default);
        Assert.HasCount(1, notices);
    }
}
