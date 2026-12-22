using System.IO;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class H3DenoMemoryTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task IsolatedLauncherFollowsComponentAuditAndPreservesArguments(bool audit)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var policy = ComponentAudit.UseTestStore(files.File("audit"), audit);
        var tools = Directory.CreateDirectory(files.File("Tools")).FullName;
        var launcher = Path.Combine(tools, H3DenoMemory.Launcher);
        var installed = Path.Combine(AppContext.BaseDirectory, "Tools", H3DenoMemory.Launcher);
        var script = Path.Combine(tools, SongClipDeno.Worker);
        var preview = Path.Combine(tools, "song_clip_deno_preview.py");
        var request = files.File("песня 1.json");
        Task<string[]> Launch() => H3DenoMemory.LaunchAsync(tools, [script, request], CancellationToken.None);
        File.WriteAllText(launcher, "wrong");
        await Assert.ThrowsAsync<InvalidDataException>(() => Launch());
        File.Copy(installed, launcher, true);
        CollectionAssert.AreEqual(new[] { launcher, script, request }, await Launch());
        CollectionAssert.AreEqual(new[] { launcher, preview, SongClipDeno.Worker, request },
            await H3DenoMemory.LaunchAsync(tools, [preview, SongClipDeno.Worker, request], CancellationToken.None));
        File.WriteAllText(launcher, "wrong");
        if (audit) await Assert.ThrowsAsync<InvalidDataException>(() => Launch());
        else await Launch();
        ComponentAudit.Invalidate(tools);
        await Assert.ThrowsAsync<InvalidDataException>(() => Launch());
        File.Copy(installed, launcher, true);
        await Launch();
        File.Delete(launcher);
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch());
    }

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public async Task OnlyUltraRequiresBothMemoryFiles(bool audit, bool preview)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var policy = ComponentAudit.UseTestStore(files.File("audit"), audit);
        var tools = Directory.CreateDirectory(files.File("Инструменты клипа")).FullName;
        var request = files.File("песня 1.json");
        var launcher = Path.Combine(tools, H3DenoMemory.Launcher);
        var module = Path.Combine(tools, H3DenoMemory.UltraModule);
        var installed = Path.Combine(AppContext.BaseDirectory, "Tools");
        string[] Arguments(string worker) => preview
            ? SongClipLivePreview.WorkerArguments(tools, worker, null, request)!
            : [Path.Combine(tools, worker), request];
        var arguments = Arguments(SongClipUltra.Worker);
        Task<string[]> Launch() => H3DenoMemory.LaunchAsync(tools, arguments, CancellationToken.None);

        File.Copy(Path.Combine(installed, H3DenoMemory.Launcher), launcher);
        foreach (var worker in new[] { SongClipDeno.Worker, SongClipDeno.AcceleratedWorker, SongClipDeno.TurboWorker,
                     SongClipDeno.SceneTurboWorker, SongClipDenoCodecOpsd.Worker })
            await H3DenoMemory.LaunchAsync(tools, Arguments(worker), CancellationToken.None);

        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch());
        File.WriteAllText(module, "wrong");
        await Assert.ThrowsAsync<InvalidDataException>(() => Launch());
        File.Copy(Path.Combine(installed, H3DenoMemory.UltraModule), module, true);
        string[] expected = [launcher, .. arguments];
        CollectionAssert.AreEqual(expected, await Launch());
        File.WriteAllText(module, "wrong");
        if (audit) await Assert.ThrowsAsync<InvalidDataException>(() => Launch());
        else await Launch();
        ComponentAudit.Invalidate(tools);
        await Assert.ThrowsAsync<InvalidDataException>(() => Launch());
        File.Copy(Path.Combine(installed, H3DenoMemory.UltraModule), module, true);
        await Launch();
        File.Delete(module);
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch());
        File.Delete(launcher);
        File.Copy(Path.Combine(installed, H3DenoMemory.UltraModule), module);
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch());
    }

    [TestMethod]
    [DataRow(SongClipDeno.FinishWorker)]
    [DataRow("song_clip_geek.py")]
    [DataRow("song_clip_glitch.py")]
    public void OtherWorkersAreNotDenoRenderers(string worker)
    {
        Assert.IsFalse(H3DenoMemory.IsRenderer(worker));
        H3MusicRunner.RequireWorkerResult("", worker, false);
    }
}
