using System.IO;
using AIHub.Models;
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
    public async Task OnlyUltraRequiresAllMemoryFilesOnStandardSongGrid(bool audit, bool preview)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var policy = ComponentAudit.UseTestStore(files.File("audit"), audit);
        var tools = Directory.CreateDirectory(files.File("Инструменты клипа")).FullName;
        var request = files.File("песня 1.json");
        var launcher = Path.Combine(tools, H3DenoMemory.Launcher);
        var module = Path.Combine(tools, H3DenoMemory.UltraModule);
        var projection = Path.Combine(tools, H3DenoMemory.Projection);
        var sparse = Path.Combine(tools, H3DenoMemory.Sparse);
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
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch());
        File.Copy(Path.Combine(installed, H3DenoMemory.Projection), projection);
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch());
        File.Copy(Path.Combine(installed, H3DenoMemory.Sparse), sparse);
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
    [DataRow(SongClipDeno.Worker)]
    [DataRow(SongClipDeno.AcceleratedWorker)]
    [DataRow(SongClipDeno.TurboWorker)]
    [DataRow(SongClipDeno.SceneTurboWorker)]
    [DataRow(SongClipDenoCodecOpsd.Worker)]
    public void GuardLongShotsIndependentlyOfPlanningMode(string worker)
    {
        SongClipMontageShot Shot(double length) => new(1, 0, length, "test", [], "cut", false, [], "", "");
        Assert.IsFalse(H3DenoMemory.NeedsGridPolicy(worker, DenoQuality.None, [Shot(5)]));
        Assert.IsTrue(H3DenoMemory.NeedsGridPolicy(worker, DenoQuality.None, [Shot(4), Shot(15)]));
        Assert.IsTrue(H3DenoMemory.NeedsGridPolicy(worker, DenoQuality.Background, [Shot(4)]));
        Assert.IsFalse(H3DenoMemory.NeedsGridPolicy(SongClipUltra.Worker, DenoQuality.None, [Shot(15)]));
        Assert.IsFalse(H3DenoMemory.NeedsGridPolicy("song_clip_montage.py", DenoQuality.None, [Shot(15)]));
    }

    [TestMethod]
    [DataRow(SongClipDeno.Worker)]
    [DataRow(SongClipDeno.AcceleratedWorker)]
    [DataRow(SongClipDeno.TurboWorker)]
    [DataRow(SongClipDeno.SceneTurboWorker)]
    [DataRow(SongClipDenoCodecOpsd.Worker)]
    [DataRow("h3_worker.py")]
    public async Task LargeGridAlwaysPinsAndForwardsTheCorrectRenderer(string worker)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var policy = ComponentAudit.UseTestStore(files.File("audit"), true);
        var tools = Directory.CreateDirectory(files.File("Инструменты клипа")).FullName;
        var request = files.File("песня 1.json");
        var installed = Path.Combine(AppContext.BaseDirectory, "Tools");
        var launcher = Path.Combine(tools, H3DenoMemory.Launcher);
        var module = Path.Combine(tools, H3DenoMemory.UltraModule);
        var projection = Path.Combine(tools, H3DenoMemory.Projection);
        var sparse = Path.Combine(tools, H3DenoMemory.Sparse);
        File.Copy(Path.Combine(installed, H3DenoMemory.Launcher), launcher);
        string[] direct = [Path.Combine(tools, worker), request];
        var preview = SongClipLivePreview.WorkerArguments(tools, worker, null, request)!;
        Task<string[]> Launch(string[] args) =>
            H3DenoMemory.LaunchAsync(tools, args, CancellationToken.None, largeGrid: worker != "h3_worker.py");

        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch(direct));
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch(preview));
        File.Copy(Path.Combine(installed, H3DenoMemory.UltraModule), module);
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch(preview));
        File.WriteAllText(projection, "wrong");
        await Assert.ThrowsAsync<InvalidDataException>(() => Launch(direct));
        File.Copy(Path.Combine(installed, H3DenoMemory.Projection), projection, true);
        await Assert.ThrowsAsync<FileNotFoundException>(() => Launch(preview));
        File.WriteAllText(sparse, "wrong");
        await Assert.ThrowsAsync<InvalidDataException>(() => Launch(direct));
        File.Copy(Path.Combine(installed, H3DenoMemory.Sparse), sparse, true);
        foreach (var args in new[] { direct, preview })
        {
            string[] expected = worker == "h3_worker.py" ? [launcher, .. args] : [launcher, "--large-grid", .. args];
            CollectionAssert.AreEqual(expected, await Launch(args));
        }
        File.WriteAllText(module, "wrong");
        await Assert.ThrowsAsync<InvalidDataException>(() => Launch(preview));
        await Assert.ThrowsAsync<InvalidDataException>(() => H3DenoMemory.LaunchAsync(tools, [SongClipUltra.Worker, request], CancellationToken.None, largeGrid: true));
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
