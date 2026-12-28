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

    internal static byte[] TinyFrame()
    {
        var encoder = new JpegBitmapEncoder();
        var bitmap = BitmapSource.Create(8, 6, 96, 96, PixelFormats.Bgr24, null,
            Enumerable.Range(0, 144).Select(i => (byte)(i * 3)).ToArray(), 24);
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var buffer = new MemoryStream();
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    [STATestMethod]
    [DataRow("@deno-preview ")]
    [DataRow("@song-clip-preview ")]
    public void BurstsKeepEveryStepAndSeparateRetriesFromDuplicates(string prefix)
    {
        var history = new SongClipFrameHistory();
        var slot = new SongClipMontageSlot(4, 10, 14);
        var first = history.Begin("a", "1");
        var receive = SongClipLivePreview.ForWorker(first, [slot]);
        var jpeg = TinyFrame();
        string Message(int pass, int step, byte[] bytes) => prefix + JsonSerializer.Serialize(new
            { kind = "scene", scene = 4, pass, step, steps = 3, jpeg = bytes });
        for (int pass = 1; pass <= 2; ++pass)
            for (int step = 1; step <= 3; ++step)
            {
                var message = Message(pass, step, jpeg);
                SongClipLivePreview.TryRead(message, receive);
                SongClipLivePreview.TryRead(message, receive);
            }
        SongClipLivePreview.TryRead(Message(3, 1, jpeg[..^8]), receive);
        Assert.AreEqual(6, history.Count);
        for (int i = 0; i < 6; i++)
        {
            Assert.AreEqual((i / 3 + 1, i % 3 + 1), (history[i].Pass, history[i].Step));
            Assert.AreEqual(slot, history[i].Slot);
            Assert.AreEqual(1, history[i].Revision);
        }
        var retry = SongClipLivePreview.ForWorker(first, [slot]);
        SongClipLivePreview.TryRead(Message(1, 1, jpeg), retry);
        Assert.AreEqual(2, history[6].Revision);
        history.End();
        var resumed = history.Begin("a", "1");
        SongClipLivePreview.TryRead(Message(3, 1, jpeg), receive);
        Assert.AreEqual(7, history.Count);
        SongClipLivePreview.TryRead(Message(1, 1, jpeg), SongClipLivePreview.ForWorker(resumed, [slot]));
        Assert.AreEqual(3, history[7].Revision);
        history.Begin("a", "2");
        Assert.AreEqual(0, history.Count);
        history.Begin("b", "2");
        SongClipLivePreview.TryRead(Message(1, 3, jpeg), retry);
        Assert.AreEqual(0, history.Count);
    }

    [TestMethod]
    public void LyricsFollowRealSceneTimesAndLeaveUnknownGapsUnmarked()
    {
        var attempt = new SongClipAttempt("1", "a", "", "", "", "",
            "[re:LOPATA]\n[00:02.00]Говорит\n[00:03.00]Припев\n[00:08.00]Припев\n", new(), "", 1)
        {
            ConfirmedTiming = [new("Говорит", 2.003, 2.75, "matched"), new("Припев", 3, 5, "addition"),
                new("Припев", 8, 9.5, "matched")]
        };
        var map = new SongClipObservationTiming(attempt);
        Assert.AreEqual(1, map.At(new(1, 0, 2)).Before);
        var first = map.At(new(2, 2, 4));
        CollectionAssert.AreEqual(new[] { 1, 2 }, first.Active);
        Assert.AreEqual("Говорит\nПрипев", first.Lyrics);
        Assert.IsNull(first.Before);
        CollectionAssert.AreEqual(new[] { 2 }, map.At(new(3, 4, 5)).Active);
        Assert.AreEqual(3, map.At(new(4, 5, 8)).Before);
        Assert.AreEqual("", map.At(new(4, 5, 8)).Lyrics);
        CollectionAssert.AreEqual(new[] { 3 }, map.At(new(5, 8, 10)).Active);
        Assert.AreEqual(3, map.At(new(6, 10, 12)).After);
        Assert.IsNull(map.At(null).Target);
        var partial = new SongClipObservationTiming(attempt with { PartialLyricTiming = true });
        Assert.IsNull(partial.At(new(4, 6, 7)).Target);
        var starts = new SongClipObservationTiming(attempt with { ConfirmedTiming = null });
        Assert.AreEqual(3, starts.At(new(5, 8, 10)).Target);
        Assert.IsNull(starts.At(new(4, 6, 7)).Target);
        var empty = new SongClipObservationTiming(attempt with { Timings = "[ar:x]\n[00:02.00][Verse]\n", ConfirmedTiming = null });
        Assert.IsNull(empty.At(new(1, 0, 2)).Target);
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
