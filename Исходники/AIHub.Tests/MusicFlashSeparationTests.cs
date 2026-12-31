using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashSeparationTests
{
    private static MusicStemReceipt Receipt(string source) =>
        new("v", "m", "v-hash", "m-hash", source, MusicSeparationRuntime.Provider, "Vulkan0", 1)
        {
            ModelRevision = MusicSeparationRuntime.ModelRevision, ModelHash = MusicSeparationRuntime.ModelHash,
            Runtime = MusicSeparationRuntime.Runtime
        };

    [TestMethod]
    public void DevicesRequireAnExplicitCapableVulkanAdapter()
    {
        static string DeviceList(params (string name, string backend, string type, long free)[] gpus) =>
            JsonSerializer.Serialize(new { schema_version = 1, devices = gpus.Select(x => new
            {
                x.name, x.backend, x.type, memory = new { free_bytes = x.free * 1048576 }
            }) });
        Assert.IsNull(VulkanSeparatorProcess.SelectDevice(DeviceList(
            ("CPU", "cpu", "cpu", 16000), ("Vulkan0", "cuda", "gpu", 4000), ("Vulkan1", "vulkan", "gpu", 767),
            ("Vulkan", "vulkan", "gpu", 9000), ("Vulkan3 -x", "vulkan", "gpu", 9000))));
        Assert.AreEqual("Vulkan1", VulkanSeparatorProcess.SelectDevice(DeviceList(
            ("Vulkan0", "vulkan", "gpu", 1000), ("Vulkan1", "vulkan", "igpu", 2000))));
        Assert.AreEqual("Vulkan2", VulkanSeparatorProcess.SelectDevice(DeviceList(("Vulkan2", "vulkan", "gpu", 768))));
    }

    [TestMethod]
    public async Task BrokenManifestAndUnusableDriverReportAreRecoverable()
    {
        Assert.IsNull(VulkanSeparatorProcess.SelectDevice(""));
        Assert.IsNull(VulkanSeparatorProcess.SelectDevice("{}"));
        Assert.IsNull(VulkanSeparatorProcess.SelectDevice("""{"schema_version":1,"devices":false}"""));
        using var example = new Example();
        await File.WriteAllTextAsync(Path.Combine(example.Root, "manifest.json"), """{"Revision":false}""");
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            MusicSeparationRuntime.VerifyToolsAsync(example.Root, default));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            MusicSeparationRuntime.VerifyToolsAsync(example.Root, new CancellationToken(true)));
    }

    [TestMethod]
    public void ResingChecksBothSeparationsAndTheirSourceHashes()
    {
        var candidate = new MusicResingCandidate(123) { Stems = Receipt("render"), RenderHash = "render" };
        var draft = new MusicResingDraft(Guid.NewGuid().ToString("N"), new("job", 0), new(1, 5), "l",
            new("s", "l"), null, [candidate])
        {
            SourceStems = Receipt("source"), SourceSha256 = "source", PreferVulkan = true
        };
        bool Valid(MusicStemReceipt r) => MusicFlashResingPublish.MatchingSeparation(draft, candidate with { Stems = r });
        var f = candidate.Stems!;
        Assert.IsTrue(Valid(f));
        Assert.IsTrue(Valid(f with { Device = "Vulkan2" }));
        Assert.IsFalse(Valid(f with { SourceHash = "another" }));
        Assert.IsFalse(Valid(f with { Device = "cpu" }));
        Assert.IsFalse(Valid(f with { ModelHash = MusicStemsCatalog.ModelHash }));
        Assert.IsFalse(Valid(f with { Runtime = "unknown" }));
        Assert.IsFalse(Valid(f with { Provider = "other" }));
        Assert.IsFalse(Valid(f with { ModelRevision = MusicStemsCatalog.ModelRevision }));
        Assert.IsFalse(Valid(f with { Gain = double.NaN }));
        Assert.IsFalse(MusicFlashResingPublish.MatchingSeparation(draft with { SourceSha256 = "other" }, candidate));
        Assert.IsFalse(MusicFlashResingPublish.MatchingSeparation(draft with { PreferVulkan = false }, candidate));
        var onnx = new MusicStemReceipt("v", "m", "v-hash", "m-hash", "render", "CPUExecutionProvider", "cpu", 1);
        Assert.IsFalse(Valid(onnx));
        draft = draft with { ClassicSourceStems = onnx with { SourceHash = "source" } };
        Assert.IsTrue(Valid(onnx));
        Assert.IsTrue(Valid(f));
        Assert.IsFalse(Valid(onnx with { ModelHash = f.ModelHash }));
    }

    [TestMethod]
    public async Task ComponentConsentCoversBothRuntimeAndModelBeforeAnyDownload()
    {
        var calls = 0;
        var prior = ComponentLicenseGate.ConfirmAsync;
        var entry = ComponentCatalog.All.Single(x => x.Id == MusicSeparationRuntime.ModelId);
        Assert.AreEqual(54919200L, entry.DownloadSizeBytes);
        Assert.Contains(MusicSeparationRuntime.ModelRevision, entry.DownloadUrl);
        Assert.AreEqual(MusicSeparationRuntime.ModelHash, entry.Sha256);
        try
        {
            ComponentLicenseGate.ConfirmAsync = (ids, _) =>
            {
                calls++;
                Assert.Contains(MusicSeparationRuntime.RuntimeId, ids);
                Assert.Contains(MusicSeparationRuntime.ModelId, ids);
                throw new OperationCanceledException();
            };
            await Assert.ThrowsAsync<OperationCanceledException>(() => MusicSeparationRuntime.PrepareAsync(true, null, default));
            Assert.AreEqual(1, calls);
        }
        finally { ComponentLicenseGate.ConfirmAsync = prior; }
    }

    [TestMethod]
    public async Task FallbackUsesItsOwnStageAndCannotSwallowCancellation()
    {
        using var sample = new Example();
        var legacy = new Stub(null);
        var fast = new Stub(new IOException("device unavailable"));
        var worker = new MusicFlashStems(fast, legacy);
        await worker.SeparateAsync("source", "hash", sample.Root, _ => { }, default);
        Assert.AreEqual(1, legacy.Calls);
        Assert.AreNotEqual(fast.Stage, legacy.Stage);
        using var ct = new CancellationTokenSource();
        ct.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            worker.SeparateAsync("source", "hash", sample.Root, _ => { }, ct.Token));
        worker = new(new Stub(new OperationCanceledException()), legacy);
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            worker.SeparateAsync("source", "hash", sample.Root, _ => { }, default));
        Assert.AreEqual(1, legacy.Calls);
    }

    [TestMethod]
    public void SixFloatChannelsProduceSynchronizedPcmWithOneGainAcrossBlocks()
    {
        using var sample = new Example();
        var expected = new[] { "vocals", "bass", "drums", "other", "piano", "guitar" };
        const int frames = 10001;
        foreach (var role in expected) sample.Track(role, frames, role == "vocals" ? .75f : .25f);
        var gain = sample.Write(frames);
        Assert.AreEqual(.49, gain, 1e-10);
        short First(string file)
        {
            var bytes = File.ReadAllBytes(Path.Combine(sample.Root, file));
            CollectionAssert.AreEqual("RIFF"u8.ToArray(), bytes[..4]);
            CollectionAssert.AreEqual("WAVEfmt "u8.ToArray(), bytes[8..16]);
            Assert.AreEqual(44100, BitConverter.ToInt32(bytes, 24));
            Assert.AreEqual(176400, BitConverter.ToInt32(bytes, 28));
            CollectionAssert.AreEqual("data"u8.ToArray(), bytes[36..40]);
            Assert.AreEqual(frames * 4, BitConverter.ToInt32(bytes, 40));
            return BitConverter.ToInt16(bytes, 44);
        }
        Assert.AreEqual(Math.Round(.75 * .49 * 32768), (double)First("v.wav"));
        Assert.AreEqual(Math.Round(1.25 * .49 * 32768), (double)First("m.wav"));
        Assert.AreEqual(44L + frames * 4L, new FileInfo(Path.Combine(sample.Root, "v.wav")).Length);
        Assert.AreEqual(44L + frames * 4L, new FileInfo(Path.Combine(sample.Root, "m.wav")).Length);
    }

    [TestMethod]
    public void IncompleteOrMalformedAudioIsNeverPaddedOrPublished()
    {
        using var sample = new Example();
        foreach (var role in new[] { "vocals", "drums", "bass", "other", "piano" }) sample.Track(role, 128, .125f);
        Assert.ThrowsExactly<InvalidDataException>(() => sample.Write(128));
        sample.Track("guitar", 127, .1f);
        Assert.ThrowsExactly<InvalidDataException>(() => sample.Write(128));
        sample.Track("guitar", 128, float.NaN);
        Assert.ThrowsExactly<InvalidDataException>(() => sample.Write(128));
        sample.Track("guitar", 128, .1f, 48000);
        Assert.ThrowsExactly<InvalidDataException>(() => sample.Write(128));
        sample.Track("guitar", 128, .1f);
        using (var stream = File.OpenWrite(Path.Combine(sample.Root, "other.wav"))) stream.SetLength(50);
        Assert.ThrowsExactly<InvalidDataException>(() => sample.Write(128));
        Assert.IsFalse(File.Exists(Path.Combine(sample.Root, "v.wav")));
    }

    [TestMethod]
    public void OutputAndMetadataKeepTheActualProvider()
    {
        using var sample = new Example();
        var jobs = new MusicGenerationJobs(sample.Root);
        var job = jobs.Create(sample.Root, sample.Root, "Проба", 1, 12, "rock", "song",
            expert: MusicFlashCatalog.Defaults(), outputSettings: new() { Format = MusicAudioFormat.Wav }, separateTracks: true);
        var variant = job.Variants[0] with { Stems = new() { Receipt = Receipt("original") } };
        var metadata = MusicStemPublisher.Metadata(job, variant, 0, "music");
        Assert.AreEqual("HT-Demucs 6s / Vulkan", metadata["LOPATA_SEPARATOR"]);
        Assert.AreEqual(MusicSeparationRuntime.ModelHash, metadata["LOPATA_SEPARATOR_SHA256"]);
        Assert.AreEqual(MusicSeparationRuntime.ModelRevision, metadata["LOPATA_SEPARATOR_REVISION"]);
        var classic = MusicStemPublisher.Metadata(job, job.Variants[0], 0, "voice");
        Assert.AreEqual("HT-Demucs 6s / ONNX", classic["LOPATA_SEPARATOR"]);
        Assert.AreEqual(MusicStemsCatalog.ModelHash, classic["LOPATA_SEPARATOR_SHA256"]);
    }

    private sealed class Stub(Exception? failure) : IMusicStemsWorker
    {
        public int Calls { get; private set; }
        public string? Stage { get; private set; }
        public Task<MusicStemReceipt> SeparateAsync(string source, string sourceHash, string folder,
            Action<string> log, CancellationToken token)
        {
            Stage = folder;
            Calls++;
            if (failure is not null) throw failure;
            return Task.FromResult(Receipt(sourceHash));
        }
    }

    private sealed class Example : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("flash-stems-").FullName;
        public double Write(int frames) => MusicSixStemMix.Write(Root, frames,
            Path.Combine(Root, "v.wav"), Path.Combine(Root, "m.wav"), default);
        public void Track(string role, int frames, float sample, int rate = 44100)
        {
            using var file = File.Create(Path.Combine(Root, role + ".wav"));
            using var writer = new BinaryWriter(file);
            writer.Write("RIFF"u8); writer.Write(50 + frames * 8); writer.Write("WAVEfmt "u8); writer.Write(18);
            writer.Write((ushort)3); writer.Write((ushort)2); writer.Write(rate); writer.Write(352800);
            writer.Write((ushort)8); writer.Write((ushort)32); writer.Write((ushort)0);
            writer.Write("fact"u8); writer.Write(4); writer.Write(frames);
            writer.Write("data"u8); writer.Write(frames * 8);
            for (var n = 0; n < frames * 2; n++) writer.Write(sample);
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }
}
