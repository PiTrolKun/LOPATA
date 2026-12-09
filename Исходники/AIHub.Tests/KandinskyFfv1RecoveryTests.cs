using System.Globalization;
using System.IO;
using System.Text.Json;
using AIHub.Services.VideoUpscale;

namespace AIHub.Tests;

[TestClass]
public sealed class KandinskyFfv1RecoveryTests
{
    private const int Width = 128, Height = 72, Frames = 24;

    [TestMethod]
    public async Task CorruptResultRecoversOnceFromTheSameMontageAndPreservesScenes()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var (montage, work, sceneFiles) = await CompletedMontageAsync(files);
        var digests = await HashesAsync(sceneFiles);
        var log = new List<string>();
        var inputs = new List<string>();
        using (var result = await PrepareAsync(montage, work, log, async (input, output, hash, validate, token) =>
        {
            inputs.Add(hash);
            await RenderFixtureAsync(input, output, validate, token, damaged: inputs.Count == 1);
        }))
        {
            Assert.AreEqual(2, inputs.Count);
            Assert.AreEqual(inputs[0], inputs[1], "Recovery must reuse the accepted Kandinsky input.");
            Assert.IsTrue(log.Any(line => line.Contains("before-move · threads=stock") && line.Contains("verified")));
            Assert.IsTrue(log.Any(line => line.Contains("enhanced-recovery") && line.Contains("resumed")));
            Assert.ThrowsExactly<IOException>(() => File.Open(result.Path, FileMode.Open, FileAccess.Write, FileShare.Read).Dispose());
            Assert.IsTrue(File.Exists(Path.Combine(Path.GetDirectoryName(result.Path)!, "enhanced.json")));
        }
        CollectionAssert.AreEqual(digests, await HashesAsync(sceneFiles));
    }

    [TestMethod]
    public async Task CorruptPreparedSourceIsRecreatedBeforeKandinskyReadsIt()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var (montage, work, sceneFiles) = await CompletedMontageAsync(files);
        var digests = await HashesAsync(sceneFiles);
        var log = new List<string>();
        string? saved = null;
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => PrepareAsync(montage, work, log, (source, _, _, _, _) =>
        {
            saved = source;
            throw new OperationCanceledException();
        }));
        Assert.IsNotNull(saved);
        await DamageFrameAsync(saved);
        var rendered = 0;
        using var accepted = await PrepareAsync(montage, work, log, (input, output, sha, validate, token) =>
        {
            rendered++;
            return RenderFixtureAsync(input, output, validate, token);
        });
        Assert.AreEqual(1, rendered);
        Assert.IsTrue(log.Any(line => line.Contains("source-recovery") && line.Contains("resumed")));
        CollectionAssert.AreEqual(digests, await HashesAsync(sceneFiles));
    }

    [TestMethod]
    public async Task MovedCheckpointRecoversFromInterruptionWithoutRenderingAgain()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var (montage, work, _) = await CompletedMontageAsync(files);
        var log = new List<string>();
        await Assert.ThrowsExactlyAsync<OperationCanceledException>(() => PrepareAsync(montage, work, log,
            async (input, output, _, validate, token) =>
            {
                await RenderFixtureAsync(input, output, validate, token);
                throw new OperationCanceledException();
            }));
        using var accepted = await PrepareAsync(montage, work, log, (_, _, _, _, _) =>
            throw new AssertFailedException("A moved and verified FFV1 should not start a new rendering pass."));
        Assert.IsTrue(File.Exists(Path.Combine(Path.GetDirectoryName(accepted.Path)!, "enhanced.json")));
        Assert.IsFalse(File.Exists(Path.Combine(Path.GetDirectoryName(accepted.Path)!, "enhanced.pending.json")));
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task UnconfirmedOutputIsNotReused(bool foreignReceipt)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var (montage, work, _) = await CompletedMontageAsync(files);
        var log = new List<string>();
        string enhanced;
        using (var result = await PrepareAsync(montage, work, log, (input, output, _, validate, token) =>
            RenderFixtureAsync(input, output, validate, token)))
            enhanced = result.Path;

        var receiptFile = Path.Combine(Path.GetDirectoryName(enhanced)!, "enhanced.json");
        if (foreignReceipt)
        {
            var otherWork = files.File("other-attempt");
            string otherReceipt;
            using (var other = await PrepareAsync(montage, otherWork, log, (input, output, _, validate, token) =>
                RenderFixtureAsync(input, output, validate, token)))
                otherReceipt = Path.Combine(Path.GetDirectoryName(other.Path)!, "enhanced.json");
            File.Copy(otherReceipt, receiptFile, true);
        }
        else File.Delete(receiptFile);

        var renders = 0;
        using var recovered = await PrepareAsync(montage, work, log, (input, output, _, validate, token) =>
        {
            renders++;
            return RenderFixtureAsync(input, output, validate, token);
        });
        Assert.AreEqual(1, renders);
        Assert.IsTrue(log.Any(line => line.Contains("enhanced-recovery") && line.Contains("resumed")));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task SecondFailureAndCancellationCannotLoopOrAcceptOutput(bool cancel)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var (montage, work, _) = await CompletedMontageAsync(files);
        using var stop = new CancellationTokenSource();
        var rendered = 0;
        Task<KandinskyRtxInput> Run() => KandinskyRtxPreparation.PrepareAsync(montage, work, null, Width, Height, Frames,
            (input, output, _, validate, token) =>
            {
                rendered++;
                return RenderFixtureAsync(input, output, validate, token, damaged: true);
            }, message => { if (cancel && message == "DenoQuality.Ffv1Recovering") stop.Cancel(); }, stop.Token);

        if (cancel) await Assert.ThrowsExactlyAsync<OperationCanceledException>(Run);
        else await Assert.ThrowsExactlyAsync<InvalidDataException>(Run);
        Assert.AreEqual(cancel ? 1 : 2, rendered);
        Assert.IsEmpty(Directory.EnumerateFiles(work, "enhanced.json", SearchOption.AllDirectories));
    }

    [TestMethod]
    public async Task ChecksRejectNativeDecodeDiagnosticsEvenWhenExitCodeIsZero()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var source = files.File("crc.mkv");
        await MakeFixtureAsync(source);
        await DamageFrameAsync(source);
        var (exit, _, diagnostic) = await UpscaleFfmpeg.ExecuteAsync(true,
            ["-v", "error", "-err_detect", "crccheck+bitstream+buffer+explode", "-count_frames", "-select_streams", "v:0",
                "-show_entries", "stream=codec_name,width,height,nb_read_frames", "-of", "json", source], default, "Tests.Ffv1");
        Assert.AreEqual(0, exit);
        Assert.IsFalse(string.IsNullOrWhiteSpace(diagnostic));
        using var lease = File.OpenRead(source);
        await Assert.ThrowsExactlyAsync<KandinskyFfv1IntegrityException>(() =>
            KandinskyFfv1Verifier.ProbeAsync(lease, Frames, (Width, Height), null, default));
    }

    [TestMethod]
    public async Task TruncatedAndMissingCheckpointsCannotBeAccepted()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var (montage, work, _) = await CompletedMontageAsync(files);
        using (var truncated = File.Open(montage, FileMode.Open, FileAccess.Write, FileShare.None))
            truncated.SetLength(truncated.Length / 2);
        using (var lease = File.OpenRead(montage))
            await Assert.ThrowsExactlyAsync<KandinskyFfv1IntegrityException>(() =>
                KandinskyFfv1Verifier.ProbeAsync(lease, Frames, (Width, Height), null, default));
        File.Delete(montage);

        await Assert.ThrowsExactlyAsync<FileNotFoundException>(() => PrepareAsync(montage, work, [],
            (_, _, _, _, _) => throw new AssertFailedException("A verified preceding checkpoint is required.")));
        Assert.IsFalse(Directory.Exists(work));
    }

    [TestMethod]
    public async Task AllDecoderThreadCountsPreservePixelsAndTimestamps()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var source = files.File("input.mkv");
        await MakeFixtureAsync(source);
        var reference = await DecodedFramesAsync(null);
        foreach (var threads in new[] { 1, 2, 4 })
        {
            using var guard = File.OpenRead(source);
            var checkedInput = await KandinskyFfv1Verifier.ProbeAsync(guard, Frames, (Width, Height), threads, default);
            Assert.AreEqual(Frames, checkedInput.Frames);
            Assert.AreEqual(reference, await DecodedFramesAsync(threads));
        }

        Task<string> DecodedFramesAsync(int? threads) => UpscaleFfmpeg.RunAsync(false,
            ["-v", "error", .. (threads is { } count ? new[] { "-threads", count.ToString(CultureInfo.InvariantCulture) } : []),
                "-i", source, "-map", "0:v:0", "-f", "framehash", "-hash", "sha256", "-"], default);
    }

    private static Task<KandinskyRtxInput> PrepareAsync(string montage, string work, List<string> log, KandinskyRtxPreparation.Render render) =>
        KandinskyRtxPreparation.PrepareAsync(montage, work, null, Width, Height, Frames, render, log.Add, default);

    private static async Task RenderFixtureAsync(string input, string output, Func<string, CancellationToken, Task> validate,
        CancellationToken token, bool damaged = false)
    {
        var temporary = Path.Combine(Path.GetDirectoryName(output)!, "test-result.mkv");
        File.Copy(input, temporary, true);
        if (damaged) await DamageFrameAsync(temporary);
        await validate(temporary, token);
        File.Move(temporary, output, true);
    }

    private static async Task<(string Montage, string Work, string[] SceneFiles)> CompletedMontageAsync(VideoPreparationTests.TestFiles files)
    {
        var montage = files.File("montage-raw.mkv");
        var scenes = new[] { files.File("scene-5.mkv"), files.File("scene-6.mkv"), files.File("worker-result.json") };
        await MakeFixtureAsync(montage);
        File.Copy(montage, scenes[0]);
        File.Copy(montage, scenes[1]);
        await File.WriteAllTextAsync(scenes[2], "{\"completedShots\":2}");
        return (montage, files.File("rtx-kandinsky"), [montage, .. scenes]);
    }

    private static Task<string[]> HashesAsync(string[] files) => Task.WhenAll(files.Select(path => UpscaleMediaTools.Hash(path, default)));

    private static Task<string> MakeFixtureAsync(string file) => UpscaleFfmpeg.RunAsync(false,
        ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=128x72:rate=24:duration=1",
            .. UpscaleMediaTools.Lossless, "-slicecrc", "1", file], default);

    private static async Task DamageFrameAsync(string file)
    {
        using var probe = JsonDocument.Parse(await UpscaleFfmpeg.RunAsync(true,
            ["-v", "error", "-select_streams", "v:0", "-show_packets", "-show_entries", "packet=pos,size", "-of", "json", file], default));
        var frame = probe.RootElement.GetProperty("packets")[0];
        var offset = long.Parse(frame.GetProperty("pos").GetString()!, CultureInfo.InvariantCulture);
        var size = long.Parse(frame.GetProperty("size").GetString()!, CultureInfo.InvariantCulture);
        using var stream = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        stream.Position = offset + size / 2;
        var value = stream.ReadByte();
        Assert.IsGreaterThanOrEqualTo(0, value);
        stream.Position--;
        stream.WriteByte((byte)(value ^ 0x80));
    }
}
