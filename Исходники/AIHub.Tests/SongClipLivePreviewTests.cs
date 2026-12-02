using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipLivePreviewTests
{
    [STATestMethod]
    [DataRow("@deno-preview ", null, "Deno")]
    [DataRow("@song-clip-preview ", "scene", "Scene")]
    [DataRow("@song-clip-preview ", "card", "Card")]
    [DataRow("@song-clip-preview ", "transition", "Transition")]
    [DataRow("@song-clip-preview ", "background", "Background")]
    public void PreviewFrameCanMoveToTheUiThread(string prefix, string? kind, string expectedKind)
    {
        var encoder = new JpegBitmapEncoder();
        var bitmap = BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgr24, null, new byte[12], 6);
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var jpeg = new MemoryStream();
        encoder.Save(jpeg);
        SongClipPreviewFrame? received = null;

        var consumed = SongClipLivePreview.TryRead(prefix + JsonSerializer.Serialize(new
        {
            kind, scene = 10, pass = 2, step = 3, steps = 5, jpeg = Convert.ToBase64String(jpeg.ToArray())
        }), frame => received = frame);

        Assert.IsTrue(consumed);
        Assert.IsNotNull(received);
        Assert.AreEqual(expectedKind, received.Kind.ToString());
        Assert.AreEqual((10, 2, 3, 5), (received.Scene, received.Pass, received.Step, received.Steps));
        Assert.AreEqual((2, 2), (received.Image.PixelWidth, received.Image.PixelHeight));
        Assert.IsTrue(received.Image.IsFrozen);
    }

    [TestMethod]
    public void MalformedPreviewIsConsumedWithoutBreakingProgress()
    {
        var published = 0;
        void Count(SongClipPreviewFrame _) => published++;

        Assert.IsTrue(SongClipLivePreview.TryRead("@song-clip-preview {", Count));
        Assert.IsTrue(SongClipLivePreview.TryRead(
            """@deno-preview {"scene":1,"pass":1,"step":1,"steps":3,"jpeg":"AQIDBAUG"}""", Count));
        Assert.IsTrue(SongClipLivePreview.TryRead("@song-clip-preview " + new string('x', 35000), Count));
        Assert.IsFalse(SongClipLivePreview.TryRead("""@motion {"kind":"progress"}""", Count));
        Assert.AreEqual(0, published);
    }

    [TestMethod]
    [DataRow("song_clip_motion.py", null, "song_clip_live_preview.py")]
    [DataRow("song_clip_montage.py", null, "song_clip_live_preview.py")]
    [DataRow("song_clip_glitch.py", null, "song_clip_live_preview.py")]
    [DataRow("h3_worker.py", null, "song_clip_live_preview.py")]
    [DataRow("song_clip_geek.py", "--run", "song_clip_live_preview.py")]
    [DataRow("song_clip_geek.py", "--cards", "song_clip_live_preview.py")]
    [DataRow("song_clip_geek.py", "--verify", null)]
    [DataRow("song_clip_geek.py", "--analyze", null)]
    [DataRow("song_clip_deno.py", null, "song_clip_deno_preview.py")]
    [DataRow("song_clip_deno_sol.py", null, "song_clip_deno_preview.py")]
    [DataRow("song_clip_deno_turbo.py", null, "song_clip_deno_preview.py")]
    [DataRow("song_clip_deno_codecopsd.py", null, "song_clip_deno_preview.py")]
    [DataRow("song_clip_deno_finish.py", null, null)]
    public void PreviewAdapterWrapsOnlySamplingAndKeepsTheOriginalRequest(string script, string? action, string? adapter)
    {
        var arguments = SongClipLivePreview.WorkerArguments("Tools", script, action, "original-request.json");

        if (adapter is null) Assert.IsNull(arguments);
        else
        {
            Assert.IsNotNull(arguments);
            Assert.AreEqual(adapter, Path.GetFileName(arguments[0]));
            Assert.AreEqual(script, arguments[1]);
            Assert.AreEqual("original-request.json", arguments[^1]);
        }
    }

    [TestMethod]
    [DataRow("song_clip_live_preview.py")]
    [DataRow("song_clip_deno_preview.py")]
    public async Task PackagedPreviewFollowsTheSharedAuditPolicy(string adapter)
    {
        using var files = new MusicProjectTests.Files();
        using var policy = ComponentAudit.UseTestStore(Path.Combine(files.Root, "receipts"), false);
        var tools = Path.Combine(files.Root, "tools");
        Directory.CreateDirectory(tools);
        var copy = Path.Combine(tools, adapter);
        var original = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Tools", adapter));
        var damaged = original.ToArray();
        damaged[0] ^= 1;
        await File.WriteAllBytesAsync(copy, damaged);
        await Assert.ThrowsAsync<InvalidDataException>(() => SongClipLivePreview.VerifyAsync(tools, adapter, default));

        await File.WriteAllBytesAsync(copy, original);
        await SongClipLivePreview.VerifyAsync(tools, adapter, default);
        await File.WriteAllBytesAsync(copy, damaged);
        await SongClipLivePreview.VerifyAsync(tools, adapter, default);
        using (ComponentAudit.ForceFull())
            await Assert.ThrowsAsync<InvalidDataException>(() => SongClipLivePreview.VerifyAsync(tools, adapter, default));

        ComponentAudit.Invalidate(tools);
        await Assert.ThrowsAsync<InvalidDataException>(() => SongClipLivePreview.VerifyAsync(tools, adapter, default));
        File.Delete(copy);
        await Assert.ThrowsAsync<FileNotFoundException>(() => SongClipLivePreview.VerifyAsync(tools, adapter, default));
    }
}
