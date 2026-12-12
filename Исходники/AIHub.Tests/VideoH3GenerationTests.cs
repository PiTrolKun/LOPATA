using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class VideoH3GenerationTests
{
    private static VideoPreparationProject Project()
    {
        var p = VideoPreparationFinishTests.ReadyProject();
        var h = VideoH3WorkspaceState.Ensure(p);
        foreach (var plan in VideoH3WorkspacePlans.From(p)) h.Plans[plan.Shot.Id] = new() { ReferenceIds = [] };
        return p;
    }
    private static VideoH3Job Job(VideoPreparationProject p) => VideoH3Job.Create(p, "project.lopataAIVid", "models", 4);

    [TestMethod, DataRow(false, "review", "H3FragmentReady"),
        DataRow(true, "review", "H3FragmentsGenerated"), DataRow(true, "automatic", "H3Generated")]
    public void CompletionMessageDistinguishesSingleTakeFromFinishedProject(bool complete, string mode, string expected)
    {
        var p = Project(); p.Generator!.H3!.Settings.RunMode = mode;
        var job = Job(p); job.Run.Complete = complete;
        Assert.AreEqual(expected, job.CompletionMessageKey);
    }

    [TestMethod]
    public void HourLongJobPreservesAllPlansAndUsesPerPlanOverrides()
    {
        var p = Project(); var h = p.Generator!.H3!; h.Settings.TargetSeconds = 3600;
        var first = VideoH3WorkspacePlans.From(p)[0]; h.Plans[first.Shot.Id].Operation = "new"; h.Plans[first.Shot.Id].Seed = 137;
        h.Plans[first.Shot.Id].Prompt = "A fixed brass clock.";
        var job = Job(p);
        Assert.AreEqual(3600, job.Items.Sum(i => i.Seconds), .000001);
        Assert.AreEqual(VideoH3WorkspacePlans.From(p).Count, job.Items.Length);
        Assert.AreEqual("new", job.Items[0].Operation); Assert.AreEqual(137L, job.Items[0].Seed);
        Assert.AreEqual("A fixed brass clock.", job.Items[0].Prompt);
    }
    [TestMethod]
    public void ResumeUsesOnlyMatchingUnfinishedRunAndChangedSettingsStartNewRun()
    {
        var p = Project(); var first = Job(p); Assert.AreSame(first.Run, Job(p).Run);
        p.Generator!.H3!.Settings.ExportName = "different-export-name"; Assert.AreSame(first.Run, Job(p).Run);
        p.Generator!.H3!.Settings.Steps++; var second = Job(p); Assert.AreNotEqual(first.Run.Id, second.Run.Id);
        second.Run.Complete = true; Assert.AreNotEqual(second.Run.Id, Job(p).Run.Id);
        Assert.IsTrue(p.Generator.H3.Runs.All(r => r.Results.Count == 0));
    }

    [TestMethod, DataRow("16:9"), DataRow("9:16"), DataRow("1:1"), DataRow("4:3"), DataRow("3:4"), DataRow("21:9")]
    public void DirectTurboKeepsBothEndSizesAndDoesNotAffectCustomSolSteps(string aspect)
    {
        var turbo = new VideoH3DenoProfile(false) { Turbo = true };
        var settings = new VideoH3Settings { Aspect = aspect, DenoSteps = 24 };
        turbo.Apply(settings);
        Assert.AreEqual(11, settings.Steps);
        Assert.IsTrue(turbo.UsesAcceleration && turbo.DirectTurbo(settings));
        var passes = turbo.Passes(settings);
        var sol = new VideoH3DenoProfile(true);
        var normal = sol.Passes(new() { Aspect = aspect, Steps = 30 });
        CollectionAssert.AreEqual(new[] { normal[0] with { Steps = 8 }, normal[2] with { Steps = 3 } }, passes);
        Assert.AreEqual((passes[0].Width, passes[0].Height), (settings.Width, settings.Height));
        Assert.IsFalse(sol.DirectTurbo(settings));
        CollectionAssert.AreEqual(new[] { 7, 3, 1 }, sol.Passes(settings).Select(p => p.Steps).ToArray());
        settings.Steps = 12;
        Assert.IsFalse(turbo.DirectTurbo(settings));
        CollectionAssert.AreEqual(new[] { 8, 2, 2 }, turbo.Passes(settings).Select(p => p.Steps).ToArray());
    }

    [TestMethod, DataRow(true, DenoQuality.Primary), DataRow(true, DenoQuality.None), DataRow(false, DenoQuality.None)]
    public void PreviousDenoJobResumesOnlyItsOriginalSchedule(bool turbo, DenoQuality quality)
    {
        var project = Project();
        var state = project.Generator!.H3!;
        state.Settings.DenoOutput = 2160;
        state.Settings.DenoQuality = quality;
        state.Settings.DenoAccelerate = true;
        state.Settings.DenoTurbo = turbo;
        var current = Job(project);
        var currentHash = current.Run.InputHash;
        // Recreate the saved identity from the previous release, independently of
        // the production fallback. Project() explicitly omits image references.
        var old = VideoShots.Copy(current.Settings);
        old.ExportName = "";
        old.RetryCount = 3;
        if (turbo) old.Steps = 12;
        var before = new StringBuilder(JsonSerializer.Serialize(old));
        void AppendResource(string name)
        {
            using var stream = typeof(VideoH3Job).Assembly.GetManifestResourceStream(name)!;
            before.Append(Convert.ToHexString(SHA256.HashData(stream)));
        }
        foreach (var name in new[] { "AIHub.VideoH3Manifest", "AIHub.VideoH3RuntimeManifest", "AIHub.H3Worker",
                     "AIHub.H3Native", "AIHub.H3Memory", "AIHub.H3Assemble", "AIHub.H3RefinementCache" })
            AppendResource(name);
        before.Append(JsonSerializer.Serialize(current.Deno))
            .Append("92AB2DF083CBB0B482B91F210760D8E805B1C4BB2015E52FDA3837F1C6B54D7A");
        if (current.MaintenanceComfy) AppendResource(VideoH3RuntimeCatalog.MaintenanceResource);
        foreach (var item in current.Items) before.Append(JsonSerializer.Serialize(item));
        current.Run.InputHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(before.ToString())));
        Assert.AreNotEqual(currentHash, current.Run.InputHash);
        var resumed = Job(project);
        Assert.AreSame(current.Run, resumed.Run);
        Assert.IsFalse(resumed.Deno!.DirectTurbo(resumed.Settings));
        Assert.AreEqual(old.Steps, resumed.Settings.Steps);
        Assert.AreEqual(3, resumed.Deno.Passes(resumed.Settings).Length);
        resumed.Run.Complete = true;
        var fresh = Job(project);
        Assert.AreNotSame(resumed.Run, fresh.Run);
        Assert.AreEqual(currentHash, fresh.Run.InputHash);
        Assert.AreEqual(turbo ? 11 : 30, fresh.Settings.Steps);
    }

    [TestMethod, DataRow("16:9"), DataRow("9:16"), DataRow("1:1"), DataRow("4:3"), DataRow("3:4"), DataRow("21:9")]
    public void BackgroundRaisesOnlyRegularSolPassSizesAndPreservesCustomCount(string aspect)
    {
        var settings = new VideoH3Settings { Aspect = aspect, DenoSteps = 24 };
        var sol = new VideoH3DenoProfile(true) { Quality = DenoQuality.Background | DenoQuality.Motion };
        sol.Apply(settings);
        var raised = sol.Passes(settings);
        Assert.AreEqual((raised[0].Width, raised[0].Height), (settings.Width, settings.Height));
        CollectionAssert.AreEqual(new[] { 16, 4, 4 }, raised.Select(pass => pass.Steps).ToArray());
        if (aspect is "16:9" or "9:16")
        {
            var sizes = raised.Select(p => aspect == "16:9" ? (p.Width, p.Height) : (p.Height, p.Width)).ToArray();
            CollectionAssert.AreEqual(new[] { (768, 432), (1024, 576), (1536, 864) }, sizes);
        }
        else Assert.IsTrue(raised.All(p => p.Width % 32 == 0 && p.Height % 32 == 0));
        var dense = sol with { Accelerate = false };
        dense.Apply(settings);
        var baseline = dense.Passes(settings);
        Assert.IsTrue(raised.Zip(baseline).All(pair => pair.First.Width > pair.Second.Width && pair.First.Height > pair.Second.Height));
        var turbo = sol with { Turbo = true };
        turbo.Apply(settings);
        CollectionAssert.AreEqual(new[] { baseline[0] with { Steps = 8 }, baseline[2] with { Steps = 3 } }, turbo.Passes(settings));
    }

    [TestMethod]
    public void QualitySelectionIsBoundToTheJobAndForwardedToTheWorker()
    {
        var project = Project();
        var settings = project.Generator!.H3!.Settings;
        settings.DenoOutput = 1080;
        settings.DenoAccelerate = true;
        var baseline = Job(project);
        var hashes = new HashSet<string> { baseline.Run.InputHash };
        var runtime = new SongClipDenoRuntime("vfx", "attention", "torch", []);
        var options = new[] { (DenoQuality.Motion, "motion"), (DenoQuality.Background, "background"),
            (DenoQuality.DenseFinish, "denseFinish"), (DenoQuality.LightDetail, "lightDetail") };
        foreach (var (flag, name) in options)
        {
            settings.DenoQuality = flag;
            var selected = Job(project);
            Assert.IsTrue(hashes.Add(selected.Run.InputHash));
            Assert.AreSame(selected.Run, Job(project).Run);
            Assert.AreEqual(2160, selected.Deno!.Output);
            var request = JsonSerializer.SerializeToElement(selected.Deno.WorkerOptions(selected.Settings, runtime, null));
            foreach (var (_, key) in options) Assert.AreEqual(key == name, request.GetProperty(key).GetBoolean());
            Assert.IsFalse(request.GetProperty("turbo").GetBoolean());
            Assert.IsFalse(request.GetProperty("directTurbo").GetBoolean());
            Assert.IsFalse(request.GetProperty("primary").GetBoolean());
            Assert.AreEqual(3, request.GetProperty("passes").GetArrayLength());
        }
        settings.DenoQuality = DenoQuality.Background | DenoQuality.LightDetail;
        Assert.ThrowsExactly<InvalidDataException>(() => Job(project));
        settings.DenoQuality = DenoQuality.None;
        Assert.AreSame(baseline.Run, Job(project).Run);
    }

    [TestMethod]
    public void DescriptionShortUsesTheVerticalWorkerGridAfterPresetValidation()
    {
        var project = Project();
        var deno = new VideoH3DenoProfile(true) { Quality = DenoQuality.Background };
        var settings = new VideoH3Settings { Aspect = "9:16", Width = deno.Width, Height = deno.Height, Steps = deno.Steps };
        VideoH3WorkspaceState.Validate(new() { Settings = settings });
        var job = VideoH3Job.CreateForItems(project, "job", "models", 4, VideoH3Catalog.ModelId,
            settings, [new("short", "short", "A clock", 5, 5, [], [], [], "extend")], deno);
        var restored = JsonSerializer.Deserialize<VideoH3Job>(JsonSerializer.Serialize(job))!;
        Assert.AreEqual((432, 768), (restored.Settings.Width, restored.Settings.Height));
        CollectionAssert.AreEqual(new VideoH3DenoPass[] { new(20, 432, 768), new(5, 576, 1024), new(5, 864, 1536) },
            restored.Deno!.Passes(restored.Settings));
    }
    [TestMethod, DataRow("sage"), DataRow("spectrum"), DataRow("turbo"), DataRow("bridge"), DataRow("short")]
    public void UnimplementedOptionsAreRejectedBeforeStartingAProcess(string option)
    {
        var p = Project(); var s = p.Generator!.H3!.Settings;
        switch (option) { case "sage": s.Attention = "sage"; break; case "spectrum": s.Spectrum = true; break;
            case "turbo": s.Turbo = "normal"; break; case "bridge": s.Continuation = "bridge"; break; case "short": s.ClipSeconds = 1; break; }
        Assert.ThrowsExactly<InvalidDataException>(() => Job(p)); Assert.AreEqual(0, p.Generator.H3.Runs.Count);
    }
    [TestMethod]
    public async Task PortableArchiveRestoresNativeContextWithExactNamesAndRejectsDamagedFiles()
    {
        using var f = new VideoPreparationTests.TestFiles(); var p = Project(); var job = Job(p); var run = job.Run;
        foreach (var name in new[] { "takes/first.mp4", "takes/first.mctx.safetensors", "takes/first.cond.safetensors" })
        {
            var source = f.File(name.Replace('/', '_')); var data = System.Text.Encoding.UTF8.GetBytes(name); File.WriteAllBytes(source, data);
            var role = "h3-run/" + run.Id + "/" + Guid.NewGuid().ToString("N");
            p.Attachments.Add(new(source, role)); run.Files.Add(new(name, role, data.Length, Convert.ToHexStringLower(SHA256.HashData(data))));
        }
        run.Takes.Add(new("first", job.Items[0].Id, job.Items[0].SceneId, "takes/first.mp4", 1, 5, ""));
        run.Results.Add(new(Guid.NewGuid().ToString("N"), "fragment", run.Files[0].Role, 5, DateTimeOffset.UtcNow,
            [new("test-model", "Synthetic fixture", "fixture", "test")]));
        var archive = f.File("native.lopataAIVid"); VideoPreparationArchive.Save(p, archive);
        var opened = VideoPreparationArchive.Load(archive, f.File("opened")); var loaded = opened.Generator!.H3!.Runs.Single();
        await VideoH3Runner.RestoreFiles(opened, loaded, f.File("output"), default);
        foreach (var file in loaded.Files) CollectionAssert.AreEqual(File.ReadAllBytes(opened.Attachments.Single(a => a.Role == file.Role).Path), File.ReadAllBytes(Path.Combine(f.File("output"), file.RelativePath)));
        File.AppendAllText(opened.Attachments.Single(a => a.Role == loaded.Files[1].Role).Path, "damaged");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => VideoH3Runner.RestoreFiles(opened, loaded, f.File("second-output"), default));
    }
    [TestMethod, DataRow("null"), DataRow("path"), DataRow("hash"), DataRow("unattached")]
    public void InvalidRunCannotEnterProjectArchive(string fault)
    {
        var p = Project(); var run = Job(p).Run;
        if (fault == "null") run.Files = null!;
        else run.Files.Add(new(fault == "path" ? "../escape.mp4" : "take.mp4", "h3-run/" + run.Id + "/file", 1, fault == "hash" ? "bad" : new string('a', 64)));
        Assert.ThrowsExactly<InvalidDataException>(p.Validate);
    }

    [TestMethod]
    public async Task FullTreeAuditLeasesLongWindowsPathsAndStillRejectsTampering()
    {
        using var f = new VideoPreparationTests.TestFiles();
        using var audit = ComponentAudit.UseTestStore(f.File("audit"), enabled: true);
        var directory = Path.Combine(f.File("deep"), new string('a', 90), new string('b', 90), new string('c', 90));
        Directory.CreateDirectory(directory); var path = Path.Combine(directory, "payload.txt"); File.WriteAllText(path, "original");
        var bytes = File.ReadAllBytes(path); var inventory = new[] { new PinnedTreeFile("payload.txt", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes))) };
        await PinnedFileTreeVerifier.VerifyAsync(directory, inventory, default);
        File.WriteAllText(path, "modified");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => PinnedFileTreeVerifier.VerifyAsync(directory, inventory, default));
    }
}
