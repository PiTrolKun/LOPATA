using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoUpscale;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class VideoUpscaleNativeTests
{
    [TestMethod, TestCategory("Native")]
    public async Task ResidentDenoFinishesTwoFragmentsWithIdenticalDecodedFramesToSeparateWorkers()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_UPSCALE_NATIVE_ROOT");
        var stand = Environment.GetEnvironmentVariable("LOPATA_DENO_UPSCALE_STAND");
        if (root is null || stand is null) { Assert.Inconclusive("Opt-in installed Deno test."); return; }
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = limit.Token;
        var work = Path.Combine(stand, "resident");
        Directory.CreateDirectory(work);
        using var audit = ComponentAudit.UseTestStore(Path.Combine(stand, "audit"), false);
        var confirm = ComponentLicenseGate.ConfirmAsync;
        ComponentLicenseGate.ConfirmAsync = (_, _) => Task.CompletedTask;
        try
        {
            await UpscaleFfmpeg.PrepareAsync(token);
            var step = new UpscaleStep { Engine = UpscaleEngine.Deno, Width = 512, Height = 288 };
            var cards = UpscaleComponents.Cards(root, new UpscaleProject { Steps = [step] });
            await using var worker = await UpscaleDeno.PrepareAsync([step], cards, new PrintProgress(), token);
            var sources = new string[2];
            for (var index = 0; index < sources.Length; index++)
            {
                sources[index] = Path.Combine(work, $"source-{index}.mkv");
                await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-y", "-f", "lavfi", "-i",
                    "testsrc2=size=512x288:rate=24", .. (index == 0 ? Array.Empty<string>() : ["-vf", "hflip"]),
                    "-frames:v", "6", "-c:v", "ffv1", sources[index]], token);
            }
            List<string> logs = [];
            for (var index = 0; index < sources.Length; index++)
                await worker.RunAsync(step, sources[index], Path.Combine(work, $"resident-{index}.mkv"), "24/1", 6,
                    logs.Add, token, index == 0 ? step : null);
            await File.WriteAllLinesAsync(Path.Combine(work, "resident.log"), logs, token);
            Assert.AreEqual(1, logs.Count(line => line.Contains("deno-effects-loaded", StringComparison.Ordinal)));
            Assert.AreEqual(2, logs.Count(line => line.Contains("deno-finish-complete", StringComparison.Ordinal)));
            for (var index = 0; index < sources.Length; index++)
            {
                var name = $"separate-{index}.mkv";
                await worker.RunAsync(step, sources[index], Path.Combine(work, name), "24/1", 6, _ => { }, token);
                var expected = await FrameHashes(name);
                CollectionAssert.AreEqual(expected, await FrameHashes($"resident-{index}.mkv"));
            }
        }
        finally { ComponentLicenseGate.ConfirmAsync = confirm; }

        async Task<string[]> FrameHashes(string name)
        {
            var hash = Path.Combine(work, name + ".framehash");
            await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-y", "-i", Path.Combine(work, name), "-an", "-f", "framehash", hash], token);
            return (await File.ReadAllLinesAsync(hash, token)).Where(line => !line.StartsWith('#')).ToArray();
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task DenoPresetProcessesUhdWithSourceRateAndAudio(bool preview)
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_UPSCALE_NATIVE_ROOT");
        var stand = Environment.GetEnvironmentVariable("LOPATA_DENO_UPSCALE_STAND");
        if (root is null || stand is null) { Assert.Inconclusive("Opt-in installed Deno test."); return; }
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = timeout.Token;
        var folder = Path.Combine(stand, preview ? "portrait-preview" : "landscape-export");
        Directory.CreateDirectory(folder);
        using var storage = UpscaleStore.UseTestRoot(Path.Combine(folder, "projects"));
        using var audit = ComponentAudit.UseTestStore(Path.Combine(stand, "audit"), enabled: !preview);
        var confirm = ComponentLicenseGate.ConfirmAsync; ComponentLicenseGate.ConfirmAsync = (_, _) => Task.CompletedTask;
        try
        {
            await UpscaleFfmpeg.PrepareAsync(token);
            var source = preview ? Environment.GetEnvironmentVariable("LOPATA_DENO_UPSCALE_SAMPLE") : null;
            if (source is null)
            {
                source = Path.Combine(folder, "source.mkv");
                await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-y", "-f", "lavfi", "-i",
                    preview ? "testsrc2=size=360x640:rate=24:duration=1.2" : "testsrc2=size=640x360:rate=30000/1001:duration=1.2",
                    "-f", "lavfi", "-i", "sine=duration=1.2", "-c:v", "ffv1", "-c:a", "pcm_s16le", "-shortest", source], token);
            }
            var media = await UpscaleMediaTools.Describe(source, token);
            var hash = await UpscaleMediaTools.Hash(source, token);
            var project = new UpscaleProject
            {
                Source = source, SourceLength = new FileInfo(source).Length, SourceSha256 = hash, Media = media,
                Mode = UpscaleMode.Deno, Steps = UpscaleCatalog.Preset(UpscaleMode.Deno, media.Height > media.Width),
                PreviewStart = preview ? .25 : 0, PreviewLength = Math.Min(1, media.Duration), ChunkSeconds = .65
            };
            var cards = UpscaleComponents.Cards(root, project);
            Assert.AreEqual(SongClipDenoComponents.VfxId, cards.Single().ModelArtifactId);
            var job = UpscalePipeline.Create(project, preview, Path.Combine(folder, "deno-4k.mp4"));
            await new UpscalePipeline().Start(job, root, new PrintProgress(), token);
            var dimensions = preview ? (2160, 3840) : (3840, 2160);
            await UpscaleMediaTools.Check(job.Output, job.Frames, dimensions.Item1, dimensions.Item2, token);
            var result = await UpscaleMediaTools.Describe(job.Output, token);
            Assert.AreEqual(media.Fps, result.Fps, .08);
            Assert.AreEqual(media.AudioStreams, result.AudioStreams);
            Assert.AreEqual(hash, await UpscaleMediaTools.Hash(source, token));
            using var probe = await UpscaleFfmpeg.ProbeAsync(job.Output, token);
            var tags = probe.RootElement.GetProperty("format").GetProperty("tags");
            var facts = JsonSerializer.Deserialize<OutputProvenance>(tags.GetProperty("comment").GetString()!)!;
            Assert.IsTrue(facts.Models.Any(m => m.Id == SongClipDenoComponents.VfxId));
            var saved = UpscaleStore.Load<UpscaleJob>(UpscaleStore.JobPath(job));
            Assert.IsTrue(saved.Complete);
            Assert.IsTrue(saved.Parts.Count > 1);
            Console.WriteLine("PASS DENO " + job.Output);
        }
        finally { ComponentLicenseGate.ConfirmAsync = confirm; }
    }

    [DataRow("Flash", "turbo")]
    [DataRow("NeuralRendering", "")]
    [DataRow("RtxVideo", "")]
    [DataRow("VfxVsr", "")]
    [DataRow("VfxUpscale", "")]
    [DataRow("DlssSr", "Performance")]
    [DataRow("Flash", "base")]
    [TestMethod]
    public async Task NeuralMethodRunsThroughActualPipelineAtNonIntegerScale(string method, string variant)
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_UPSCALE_NATIVE_ROOT");
        if (string.IsNullOrWhiteSpace(root)) { Assert.Inconclusive("Opt-in real GPU integration: LOPATA_UPSCALE_NATIVE_ROOT"); return; }
        var allowDownload = Environment.GetEnvironmentVariable("LOPATA_UPSCALE_NATIVE_DOWNLOAD") == "1";
        if (variant == "base" && !allowDownload) { Assert.Inconclusive("Explicit opt-in for Base component download."); return; }
        var engine = Enum.Parse<UpscaleEngine>(method);
        var evidence = Path.Combine(root, "Integration", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + method + "-" + variant);
        Directory.CreateDirectory(evidence);
        using var storage = UpscaleStore.UseTestRoot(Path.Combine(evidence, "projects"));
        using var audit = ComponentAudit.UseTestStore(Path.Combine(root, "Integration", "audit"), engine == UpscaleEngine.DlssSr);
        var confirm = ComponentLicenseGate.ConfirmAsync; ComponentLicenseGate.ConfirmAsync = (_, _) => Task.CompletedTask;
        try {
            await UpscaleFfmpeg.PrepareAsync(CancellationToken.None);
            var source = Path.Combine(evidence, "source.mkv");
            await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=864x480:rate=24:duration=1", "-f", "lavfi", "-i", "sine=duration=1", "-c:v", "ffv1", "-c:a", "pcm_s16le", "-shortest", source], CancellationToken.None);
            var media = await UpscaleMediaTools.Describe(source, CancellationToken.None);
            var hash = await UpscaleMediaTools.Hash(source, CancellationToken.None);
            var step = UpscaleCatalog.New(engine, 1920, 1080);
            if (engine == UpscaleEngine.Flash) step.Parameters["mode"] = variant;
            if (engine == UpscaleEngine.DlssSr) step.Parameters["upscale_dlss_mode"] = variant;
            var p = new UpscaleProject { Source = source, SourceLength = new FileInfo(source).Length, SourceSha256 = hash, Media = media,
                Mode = UpscaleMode.Manual, PreviewLength = 1, Steps = [step] };
            using var prepare = new UpscaleComponents();
            var prepared = await prepare.PrepareAsync(root, p, false, null, CancellationToken.None);
            if (!prepared && variant == "base")
                prepared = await prepare.PrepareAsync(root, p, true, new DownloadProgress(), CancellationToken.None);
            Assert.IsTrue(prepared, engine + " components");
            var job = UpscalePipeline.Create(p, true, Path.Combine(evidence, method + ".mp4"));
            Console.WriteLine("INTEGRATION " + engine + " " + UpscaleStore.JobPath(job));
            await new UpscalePipeline().Start(job, root, new PrintProgress(), CancellationToken.None);
            await UpscaleMediaTools.Check(job.Output, 24, 1920, 1080, CancellationToken.None);
            Console.WriteLine("PASS " + engine + " " + job.Output);
        } finally { ComponentLicenseGate.ConfirmAsync = confirm; }
    }

    private sealed class DownloadProgress : IProgress<AIHub.Models.ManagedModelDownloadProgress>
    {
        private long _last;
        public void Report(AIHub.Models.ManagedModelDownloadProgress progress)
        {
            if (progress.Stage != "downloading" || progress.DownloadedBytes - _last < 64L * 1024 * 1024) return;
            _last = progress.DownloadedBytes;
            Console.WriteLine($"Download {progress.FileName} {_last}/{progress.TotalBytes} {progress.BytesPerSecond:0} B/s");
        }
    }

    private sealed class PrintProgress : IProgress<UpscaleProgress>
    { public void Report(UpscaleProgress p) => Console.WriteLine(p.Detail); }

    [TestMethod]
    public async Task HeavyPresetRunsBothFlashPassesBlendAndEncodedRecoveryParts()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_UPSCALE_NATIVE_ROOT");
        if (string.IsNullOrWhiteSpace(root)) { Assert.Inconclusive("Opt-in real GPU integration: LOPATA_UPSCALE_NATIVE_ROOT"); return; }
        var evidence = Path.Combine(root, "Integration", "heavy-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")); Directory.CreateDirectory(evidence);
        using var storage = UpscaleStore.UseTestRoot(Path.Combine(evidence, "projects"));
        using var audit = ComponentAudit.UseTestStore(Path.Combine(evidence, "audit"), false);
        var confirm = ComponentLicenseGate.ConfirmAsync; ComponentLicenseGate.ConfirmAsync = (_, _) => Task.CompletedTask;
        try {
            await UpscaleFfmpeg.PrepareAsync(CancellationToken.None);
            var source = Path.Combine(evidence, "source.mkv");
            await UpscaleFfmpeg.RunAsync(false, ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=24:duration=1", "-c:v", "ffv1", source], CancellationToken.None);
            var p = new UpscaleProject { Source = source, SourceLength = new FileInfo(source).Length, SourceSha256 = await UpscaleMediaTools.Hash(source, CancellationToken.None),
                Media = await UpscaleMediaTools.Describe(source, CancellationToken.None), Mode = UpscaleMode.Heavy, Steps = UpscaleCatalog.Preset(UpscaleMode.Heavy), PreviewLength = 1 };
            var job = UpscalePipeline.Create(p, true, Path.Combine(evidence, "Heavy.mp4"));
            await new UpscalePipeline().Start(job, root, new PrintProgress(), CancellationToken.None);
            await UpscaleMediaTools.Check(job.Output, 24, 3840, 2160, CancellationToken.None);
            var saved = UpscaleStore.Load<UpscaleJob>(UpscaleStore.JobPath(job));
            Assert.IsTrue(saved.Complete); Assert.AreEqual(1, saved.Parts.Count);
            Console.WriteLine("PASS HEAVY " + job.Output);
        } finally { ComponentLicenseGate.ConfirmAsync = confirm; }
    }
}
