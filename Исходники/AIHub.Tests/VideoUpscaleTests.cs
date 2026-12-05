using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoUpscale;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class VideoUpscaleTests
{
    [TestMethod]
    public void EmptyManualChainCanBeSavedAndEditedButNeverRun()
    {
        var project = new UpscaleProject { Mode = UpscaleMode.Manual, Steps = [] };
        UpscaleCatalog.Validate(project, allowEmptyChain: true);
        var restored = UpscaleStore.Clone(project); Assert.AreEqual(0, restored.Steps.Count);
        Assert.Throws<InvalidOperationException>(() => UpscaleCatalog.Validate(restored));
        restored.Steps.Add(UpscaleCatalog.New(UpscaleEngine.Scale)); UpscaleCatalog.Validate(restored);
    }
    [TestMethod]
    public void PresetsAreRealChainsAndRejectUnsupportedCalibration()
    {
        foreach (var mode in Enum.GetValues<UpscaleMode>()) {
            var p = new UpscaleProject { Mode = mode, Steps = UpscaleCatalog.Preset(mode) }; UpscaleCatalog.Validate(p);
            var expected = mode switch
            {
                UpscaleMode.Deno => (UpscaleEngine.Deno, 3840, 2160),
                UpscaleMode.Kandinsky => (UpscaleEngine.Kandinsky, 1920, 1080),
                _ => (UpscaleEngine.Scale, 3840, 2160)
            };
            Assert.AreEqual(expected, (p.Steps[^1].Engine, p.Steps[^1].Width, p.Steps[^1].Height));
            if (mode == UpscaleMode.Heavy) { Assert.AreEqual(2, p.Steps.Count(s => s.Engine == UpscaleEngine.Flash)); Assert.AreEqual(.25, p.Steps[^2].Mix); }
        }
        var vertical = UpscaleCatalog.Preset(UpscaleMode.Deno, vertical: true).Single();
        Assert.AreEqual((2160, 3840), (vertical.Width, vertical.Height));
        var unsupported = new UpscaleProject { Mode = UpscaleMode.Deno, Steps = [UpscaleCatalog.New(UpscaleEngine.Deno, 7680, 4320)] };
        Assert.Throws<InvalidOperationException>(() => UpscaleCatalog.Validate(unsupported));
        var invalid = new UpscaleProject { Steps = [UpscaleCatalog.New(UpscaleEngine.Flash)] };
        invalid.Steps[0].Parameters["decode_every"] = "6";
        Assert.Throws<InvalidOperationException>(() => UpscaleCatalog.Validate(invalid));
        invalid.Steps[0].Parameters["decode_every"] = "4"; invalid.Steps[0].Parameters["nr_passes"] = "2";
        Assert.Throws<InvalidOperationException>(() => UpscaleCatalog.Validate(invalid));
    }
    [TestMethod]
    public void PreviewIsBoundedAndProcessingFingerprintIgnoresPlaybackPosition()
    {
        var p = new UpscaleProject { Source = Path.GetFullPath("example.mkv"), Steps = UpscaleCatalog.Preset(UpscaleMode.Manual), Media = new() { Frames = 2400, Duration = 100, Fps = 24 } };
        var before = UpscaleCatalog.Fingerprint(p); p.PreviewStart = 80; Assert.AreEqual(before, UpscaleCatalog.Fingerprint(p));
        p.PreviewLength = 6; Assert.Throws<InvalidDataException>(() => UpscaleCatalog.Validate(p));
        p.PreviewLength = 5; p.Steps[0].Mix = .5; Assert.AreNotEqual(before, UpscaleCatalog.Fingerprint(p));
        Assert.Throws<InvalidDataException>(() => UpscaleStore.ProjectPath("../../escape"));
    }

    [TestMethod]
    public void VisualEnhancerUpdatesKeepTheSavedProjectAndItsPriorPartsCompatible()
    {
        var saved = JsonSerializer.Deserialize<UpscaleProject>("""{"Steps":[{"Engine":6}]}""")!;
        var root = Path.GetFullPath("models");
        var originalFingerprint = UpscaleCatalog.Fingerprint(saved);
        var original = UpscaleComponents.Cards(root, saved).Single();
        Assert.AreEqual(UpscaleComponents.VisualEnhancerLegacyId, original.ModelArtifactId);
        Assert.AreEqual("21.0", original.Revision);
        Assert.AreEqual(originalFingerprint, UpscaleCatalog.Fingerprint(UpscaleStore.Clone(saved)));

        var updated = UpscaleStore.Clone(saved);
        updated.VisualEnhancerVersion = UpscaleComponents.VisualEnhancerCurrent;
        var current = UpscaleComponents.Cards(root, updated).Single();
        Assert.AreEqual(UpscaleComponents.VisualEnhancerCurrentId, current.ModelArtifactId);
        Assert.AreNotEqual(original.InstallDirectory, current.InstallDirectory);
        Assert.AreNotEqual(originalFingerprint, UpscaleCatalog.Fingerprint(updated));
        Assert.AreEqual("27.5", UpscaleStore.Clone(updated).VisualEnhancerVersion);
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task VisualEnhancerMaintenanceArchiveWorksThroughTheNativeApplicationPipeline()
    {
        var archive = Environment.GetEnvironmentVariable("LOPATA_MAINTENANCE_VISUAL_ENHANCER_ARCHIVE");
        var stand = Environment.GetEnvironmentVariable("LOPATA_UPDATE_STAND_ROOT");
        if (archive is null || stand is null)
        {
            Assert.Inconclusive("The verified archive and an isolated profile are required.");
            return;
        }
        Assert.AreEqual(Path.GetFullPath(stand), AppDataPaths.BaseDirectory);
        var folder = Path.Combine(stand, "ve-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        using var storage = UpscaleStore.UseTestRoot(Path.Combine(folder, "projects"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = timeout.Token;
        var gate = ComponentLicenseGate.ConfirmAsync;
        ComponentLicenseGate.ConfirmAsync = (_, _) => Task.CompletedTask;
        try
        {
            await UpscaleFfmpeg.PrepareAsync(token);
            var source = Path.Combine(folder, "source.mkv");
            await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=1",
                "-f", "lavfi", "-i", "sine=duration=1", "-c:v", "ffv1", "-c:a", "pcm_s16le", "-shortest", source], token);
            var project = new UpscaleProject { Source = source, SourceLength = new FileInfo(source).Length,
                SourceSha256 = await UpscaleMediaTools.Hash(source, token), Media = await UpscaleMediaTools.Describe(source, token),
                Steps = [UpscaleCatalog.New(UpscaleEngine.DlssSr, 1280, 720)],
                VisualEnhancerVersion = UpscaleComponents.VisualEnhancerCurrent };
            var card = UpscaleComponents.Cards(folder, project).Single();
            Directory.CreateDirectory(card.InstallDirectory);
            File.Copy(archive, Path.Combine(card.InstallDirectory, card.Files.Single().RelativePath));
            using var preparation = new UpscaleComponents();
            Assert.IsTrue(await preparation.PrepareAsync(folder, project, false, null, token));
            var output = Path.Combine(folder, "output.mp4");
            var job = UpscalePipeline.Create(project, false, output);
            Assert.AreEqual(output, await new UpscalePipeline().Start(job, folder, new InlineProgress(_ => {}), token));
            await UpscaleMediaTools.Check(output, 24, 1280, 720, token);
            using var probe = await UpscaleFfmpeg.ProbeAsync(output, token);
            Assert.AreEqual(2, probe.RootElement.GetProperty("streams").GetArrayLength());
            var restored = UpscaleStore.Load<UpscaleJob>(UpscaleStore.JobPath(job));
            Assert.AreEqual("27.5", restored.Project.VisualEnhancerVersion);
            Assert.IsTrue(JsonSerializer.Serialize(restored.Components).Contains(UpscaleComponents.VisualEnhancerCurrentId, StringComparison.Ordinal));
        }
        finally { ComponentLicenseGate.ConfirmAsync = gate; }
    }

    [TestMethod]
    public void AtomicProjectCanRecoverPreviousRecord()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lopata-upscale-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "project.json"); var p = new UpscaleProject { Name = "первый" };
        UpscaleStore.Save(file, p); p.Name = "второй"; UpscaleStore.Save(file, p);
        File.WriteAllText(file, "{interrupted"); Assert.AreEqual("первый", UpscaleStore.Load<UpscaleProject>(file).Name);
    }
    [TestMethod]
    public void EveryMethodHasLocalizedNamesAndHumanParameterHelp()
    {
        foreach (var language in new[] { "ru", "en" }) {
            var l = new LocalizationService(); l.Load(language);
            foreach (var engine in Enum.GetValues<UpscaleEngine>()) {
                var name = "VideoUpscale.Engine." + engine; Assert.AreNotEqual(name, l.T(name)); Assert.AreNotEqual(name + ".Help", l.T(name + ".Help"));
                foreach (var p in UpscaleCatalog.Parameters(engine)) { Assert.AreNotEqual(p.NameKey, l.T(p.NameKey)); Assert.AreNotEqual(p.HelpKey, l.T(p.HelpKey)); }
            }
        }
    }
    [TestMethod]
    public async Task RealPipelineStopsResumesAndPreservesFramesAudioAndProvenance()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lopata-upscale-native-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        using var storage = UpscaleStore.UseTestRoot(Path.Combine(folder, "projects"));
        using var audit = ComponentAudit.UseTestStore(Path.Combine(folder, "audit"), false);
        var gate = ComponentLicenseGate.ConfirmAsync; ComponentLicenseGate.ConfirmAsync = (_, _) => Task.CompletedTask;
        try {
            await UpscaleFfmpeg.PrepareAsync(CancellationToken.None);
            var source = Path.Combine(folder, "source.mkv");
            await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=1", "-f", "lavfi", "-i", "sine=duration=1", "-c:v", "ffv1", "-c:a", "pcm_s16le", "-shortest", source], CancellationToken.None);
            var p = new UpscaleProject { Source = source, SourceLength = new FileInfo(source).Length, SourceSha256 = await UpscaleMediaTools.Hash(source, CancellationToken.None),
                Media = await UpscaleMediaTools.Describe(source, CancellationToken.None), Steps = [UpscaleCatalog.New(UpscaleEngine.Scale, 640, 360)], PreviewLength = 1 };
            p.Steps[0].Algorithm = "bicubic";
            p.Steps[0].Parameters["denoise"] = "1.03";
            p.Steps[0].Parameters["sharpen"] = "0.23";
            var job = UpscalePipeline.Create(p, false, Path.Combine(folder, "result.mp4")); job.ChunkFrames = 12; UpscaleStore.Save(UpscaleStore.JobPath(job), job);
            Assert.AreEqual(UpscaleStore.JobPath(job), job.Project.LastJob);
            using var stop = new CancellationTokenSource();
            var progress = new InlineProgress(value => { if (value.Detail.StartsWith("2/2", StringComparison.Ordinal)) stop.Cancel(); });
            await Assert.ThrowsAsync<OperationCanceledException>(() => new UpscalePipeline().Start(job, "", progress, stop.Token));
            var interrupted = UpscaleStore.Load<UpscaleJob>(UpscaleStore.JobPath(job)); Assert.IsTrue(interrupted.Parts.ContainsKey("0/ready"));
            var partial = UpscaleAssembly.Available(interrupted, Path.Combine(folder, "partial.mp4"));
            await UpscaleAssembly.StartPartial(partial, new InlineProgress(_ => {}), CancellationToken.None, "Partial export");
            await UpscaleMediaTools.Check(partial.Output, 12, 640, 360, CancellationToken.None);
            using (var info = await UpscaleFfmpeg.ProbeAsync(partial.Output, CancellationToken.None))
                StringAssert.Contains(info.RootElement.GetProperty("format").GetProperty("tags").GetProperty("comment").GetString(), "video-upscale/partial/frames-0-11");
            var partTime = File.GetLastWriteTimeUtc(interrupted.Parts["0/ready"].Path);
            await new UpscalePipeline().Start(job, "", new InlineProgress(_ => {}), CancellationToken.None);
            Assert.AreEqual(partTime, File.GetLastWriteTimeUtc(interrupted.Parts["0/ready"].Path));
            using var probe = await UpscaleFfmpeg.ProbeAsync(job.Output, CancellationToken.None);
            Assert.AreEqual(2, probe.RootElement.GetProperty("streams").GetArrayLength());
            var provenance = probe.RootElement.GetProperty("format").GetProperty("tags").GetProperty("comment").GetString()!;
            Assert.AreEqual("LOPATA", JsonDocument.Parse(provenance).RootElement.GetProperty("Program").GetString());
            Assert.IsFalse(provenance.Contains(folder, StringComparison.Ordinal));
            Assert.AreEqual(p.SourceSha256, await UpscaleMediaTools.Hash(source, CancellationToken.None));
            await UpscaleMediaTools.Check(job.Output, 24, 640, 360, CancellationToken.None);
            // A damaged ready part is repaired on explicit resume; the other ready part is reused.
            var saved = UpscaleStore.Load<UpscaleJob>(UpscaleStore.JobPath(job));
            var secondTime = File.GetLastWriteTimeUtc(saved.Parts["1/ready"].Path);
            File.WriteAllText(saved.Parts["0/ready"].Path, "interrupted part");
            saved.Complete = false; saved.FinalArtifact = null; saved.Output = Path.Combine(folder, "repaired.mp4"); UpscaleStore.Save(UpscaleStore.JobPath(saved), saved);
            await new UpscalePipeline().Start(saved, "", new InlineProgress(_ => {}), CancellationToken.None);
            Assert.AreEqual(secondTime, File.GetLastWriteTimeUtc(saved.Parts["1/ready"].Path));
            await UpscaleMediaTools.Check(saved.Output, 24, 640, 360, CancellationToken.None);
        } finally { ComponentLicenseGate.ConfirmAsync = gate; }
    }
    private sealed class InlineProgress(Action<UpscaleProgress> callback) : IProgress<UpscaleProgress> { public void Report(UpscaleProgress value) => callback(value); }
    [TestMethod]
    public async Task FastSeekKeepsExactlyTheSameFramesAsFullDecodeAtFractionalRate()
    {
        var folder = Path.Combine(Path.GetTempPath(), "lopata-upscale-seek-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        var source = Path.Combine(folder, "source.mkv"); var fast = Path.Combine(folder, "fast.mkv"); var reference = Path.Combine(folder, "reference.mkv");
        await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24000/1001:duration=2", "-c:v", "ffv1", source], CancellationToken.None);
        var media = await UpscaleMediaTools.Describe(source, CancellationToken.None);
        await UpscaleMediaTools.Cut(source, fast, media, 12, 24, CancellationToken.None);
        await UpscaleMediaTools.Filter(source, reference, "fps=24000/1001,trim=start_frame=12:end_frame=36,setpts=PTS-STARTPTS,setsar=1", CancellationToken.None);
        await UpscaleMediaTools.Check(fast, 24, 320, 180, CancellationToken.None);
        foreach (var p in new[] { fast, reference }) await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-i", p, "-c:v", "rawvideo", "-pix_fmt", "gbrp16le", "-f", "rawvideo", p + ".raw"], CancellationToken.None);
        Assert.AreEqual(await UpscaleMediaTools.Hash(reference + ".raw", CancellationToken.None), await UpscaleMediaTools.Hash(fast + ".raw", CancellationToken.None));
    }
}
