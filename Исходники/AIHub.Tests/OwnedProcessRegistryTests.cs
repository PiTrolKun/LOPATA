using AIHub.Services;
using System.Diagnostics;

namespace AIHub.Tests;

[TestClass]
public sealed class OwnedProcessRegistryTests
{
    private static ProcessStartInfo Command(string command) => new("cmd.exe")
    {
        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        ArgumentList = { "/d", "/c", command }
    };

    [TestMethod]
    public async Task DisposalStopsOwnedProcessButNotExternalProcess()
    {
        using var external = Process.Start(Command("ping -n 60 127.0.0.1 >nul"))!;
        using var registry = new OwnedProcessRegistry();
        using var child = registry.Start(Command("ping -n 60 127.0.0.1 >nul"), "test");
        try
        {
            Assert.AreEqual(child.Id, registry.GetSnapshot().Single().Pid);
            registry.Dispose();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await child.WaitForExitAsync(timeout.Token);
            Assert.IsFalse(external.HasExited);
        }
        finally { if (!external.HasExited) { external.Kill(true); await external.WaitForExitAsync(); } }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task ExitingParentRetiresItsDescendantAndUnregistersWholeJob(bool console)
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        using var registry = new OwnedProcessRegistry();
        // Start a child that outlives the short parent. The unregistered control
        // has the exact same executable and is never adopted by the registry.
        using var external = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "ping.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-n", "60", "127.0.0.1" }
        })!;
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"))
        {
            UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory,
            ArgumentList = { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                "Start-Process -FilePath ping.exe -ArgumentList '-n','60','127.0.0.1' -WindowStyle Hidden; Start-Sleep -Milliseconds 600" }
        };
        try
        {
            using var parent = console ? registry.StartConsole(info, "test.parent", Path.Combine(files.Root, "echo.txt"))
                : registry.Start(info, "test.parent");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(7));
            var children = new List<Process>();
            try
            {
                while (children.Count < 1)
                {
                    if (parent.HasExited) Assert.Fail("The fixture failed to launch its dependent process.");
                    foreach (var pid in registry.GetResourceProcessIds().Where(pid => pid != Environment.ProcessId && pid != parent.Id))
                    {
                        if (children.Any(child => child.Id == pid)) continue;
                        var child = Process.GetProcessById(pid);
                        _ = child.SafeHandle;
                        if (child.ProcessName.Equals("ping", StringComparison.OrdinalIgnoreCase)) children.Add(child);
                        else child.Dispose();
                    }
                    await Task.Delay(20, timeout.Token);
                }
                await parent.WaitForExitAsync(timeout.Token);
                await Task.WhenAll(children.Select(child => child.WaitForExitAsync(timeout.Token)));
                while (registry.EmergencyWorkers().Count > 0) await Task.Delay(20, timeout.Token);
                Assert.IsFalse(external.HasExited);
            }
            finally { foreach (var child in children) child.Dispose(); }
        }
        finally { if (!external.HasExited) { external.Kill(true); await external.WaitForExitAsync(); } }
    }

    [TestMethod]
    public async Task RapidExitKeepsOutputAndRemovesTracking()
    {
        using var registry = new OwnedProcessRegistry();
        for (var i = 0; i < 30; i++)
        {
            using var child = registry.Start(Command("echo owned-output"), "short probe");
            Assert.AreEqual("owned-output", (await child.StandardOutput.ReadToEndAsync()).Trim());
            await child.WaitForExitAsync();
        }
        Assert.AreEqual(0, registry.GetSnapshot().Count);
    }

    [TestMethod]
    public void StartFailureLeavesNoWorker()
    {
        using var registry = new OwnedProcessRegistry();
        Assert.Throws<System.ComponentModel.Win32Exception>(() => registry.Start(new ProcessStartInfo("missing-" + Guid.NewGuid() + ".exe") { UseShellExecute = false }, "missing"));
        Assert.AreEqual(0, registry.GetSnapshot().Count);
    }

    [TestMethod]
    public void ShellAndRetiredOwnerCannotStartWorkers()
    {
        using var registry = new OwnedProcessRegistry();
        Assert.Throws<ArgumentException>(() => registry.Start(new ProcessStartInfo("anything") { UseShellExecute = true }, "external"));
        registry.Dispose();
        Assert.Throws<ObjectDisposedException>(() => registry.Start(Command("echo forbidden"), "retired"));
    }

    [TestMethod]
    public async Task QdrantDoesNotStartOrCreateStorageAtConstruction()
    {
        var directory = Path.Combine(Path.GetTempPath(), "lopata-qdrant-" + Guid.NewGuid().ToString("N"));
        var runtime = new QdrantRuntime(new QdrantOptions { DataDirectory = directory });
        Assert.IsNull(runtime.Pid);
        Assert.AreEqual("Stopped", runtime.State);
        Assert.IsFalse(Directory.Exists(directory));
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => runtime.StartAsync(cancelled.Token));
        Assert.IsFalse(Directory.Exists(directory));
        await runtime.ShutdownAsync();
    }
}
