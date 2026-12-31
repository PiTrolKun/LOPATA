using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashAlignmentTests
{
    private static string Snapshot(string path, string device = "cuda:1", long free = 3072, long total = 4096) =>
        JsonSerializer.Serialize(new
        {
            prefix = AppContext.BaseDirectory, paths = new[] { path }, device, free, total_video = total,
            reason = "Verified", devices = new[] { new { device = "cuda:1", name = "Test GPU", free = 3072 } }
        });

    [TestMethod]
    public void ReusedProbeHonorsTheSamePythonRootDeviceAndMemoryChecks()
    {
        var root = AppContext.BaseDirectory;
        var path = Path.Combine(root, "Lib", "site-packages");
        var gpu = ManagedPythonHardwareProbe.Parse(root, Snapshot(path));
        Assert.AreEqual("cuda:1", gpu.Device);
        Assert.AreEqual(3072L, gpu.FreeBytes);
        Assert.ThrowsExactly<InvalidDataException>(() =>
            ManagedPythonHardwareProbe.Parse(root, Snapshot(Path.Combine(root, "..", "unverified"))));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            ManagedPythonHardwareProbe.Parse(Path.Combine(root, "another"), Snapshot(path)));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            ManagedPythonHardwareProbe.Parse(root, Snapshot(path, "cuda:xyz")));
        Assert.ThrowsExactly<InvalidDataException>(() =>
            ManagedPythonHardwareProbe.Parse(root, Snapshot(path, free: 5000)));
    }

    [TestMethod]
    public async Task ReusedProbeWaitsForOneBoundedReplyWhileTheWorkerWaitsForInput()
    {
        var payload = new string('p', 4095) + "\r\n";
        using var stream = new ReplyStream(payload);
        using var reader = new StreamReader(stream);
        Assert.AreEqual(payload, await PythonRuntimeHealthProbe.ReadBoundedAsync(reader, CancellationToken.None, singleReply: true));
    }

    [TestMethod]
    public async Task ProbeRejectsExtraDataAndOversizedRepliesWithoutWeakeningOrdinaryReads()
    {
        using var extra = new StreamReader(new MemoryStream("one\ntwo\n"u8.ToArray()));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            PythonRuntimeHealthProbe.ReadBoundedAsync(extra, CancellationToken.None, singleReply: true));
        using var oversized = new StreamReader(new MemoryStream(Encoding.UTF8.GetBytes(new string('x', 32768) + "\n")));
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            PythonRuntimeHealthProbe.ReadBoundedAsync(oversized, CancellationToken.None, singleReply: true));
        using var regular = new StreamReader(new MemoryStream("one\ntwo\n"u8.ToArray()));
        Assert.AreEqual("one\ntwo\n", await PythonRuntimeHealthProbe.ReadBoundedAsync(regular, CancellationToken.None));
    }

    [TestMethod]
    public async Task PhysicalFlashCanCancelAfterSelectionAndDisposeTheWaitingGpuWorkerTwice()
    {
        if (Environment.GetEnvironmentVariable("LOPATA_CHECK_FLASH_ALIGN_CANCEL") != "1") return;
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        await using var shared = new MusicLyricsWorkerProcess(_ => { });
        var runtime = await ManagedPythonRuntime.ResolveAsync("auto", timeout.Token, MusicLyricsDevicePolicy.Profiles,
            singleProfileProbe: shared.ProbeAsync);
        Assert.IsTrue(shared.Ready, "Physical test requires a single compatible prepared GPU profile.");
        var request = Path.Combine(AppContext.BaseDirectory, "never-sent.json");
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            shared.ContinueAsync(runtime with { Device = "cpu" }, request, timeout.Token));
        timeout.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            shared.ContinueAsync(runtime, request, timeout.Token));
        await shared.DisposeAsync();
        Assert.IsFalse(shared.Ready);
        await shared.DisposeAsync();
        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
            shared.ContinueAsync(runtime, request, CancellationToken.None));
    }

    private sealed class ReplyStream(string value) : MemoryStream(Encoding.UTF8.GetBytes(value))
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (Position == Length) throw new InvalidOperationException("The child is waiting on standard input.");
            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
