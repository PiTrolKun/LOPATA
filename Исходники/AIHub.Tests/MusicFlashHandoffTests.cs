using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using NAudio.Wave;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicFlashHandoffTests
{
    [TestMethod]
    public void NextStereoFrameFollowsDeviceBuffersAndSkippedAudioOfTheCorrectTake()
    {
        var queue = new MusicFlashPcmQueue();
        Assert.IsTrue(queue.Append(new byte[800]));
        queue.Clear();
        var start = queue.Written;
        Assert.IsTrue(queue.Append(new byte[400], muted: true));
        Assert.IsTrue(queue.Append(new byte[800]));
        Assert.IsTrue(queue.Append(new byte[8000]));
        var device = new byte[600];
        Assert.AreEqual(device.Length, queue.Read(device, 0, device.Length));
        var end = queue.Written;
        Assert.IsTrue(queue.Append(new byte[1024])); // A later take is already buffered.
        var data = new byte[end - start];
        var stereo = MemoryMarshal.Cast<byte, short>(data.AsSpan());
        for (int i = 0; i < stereo.Length; i += 2) {
            stereo[i] = (short)(8000 + i);
            stereo[i + 1] = (short)-stereo[i];
        }
        using var file = new RawSourceWaveStream(new MemoryStream(data), queue.WaveFormat);
        Assert.IsFalse(queue.TrySwitch(file, end, queue.Written));
        Assert.IsTrue(queue.TrySwitch(file, start, end));
        var tail = new byte[data.Length - 1000];
        Assert.AreEqual(360, queue.Read(tail, 0, 360));
        Assert.AreEqual(tail.Length - 360, queue.Read(tail, 360, tail.Length - 360));
        Assert.AreEqual(0, queue.Read(device, 0, device.Length));
        var mixed = MemoryMarshal.Cast<byte, short>(tail);
        for (int i = 0; i < 960; i++) {
            Assert.AreEqual((short)(stereo[500 + 2 * i] * i / 959), mixed[2 * i]);
            Assert.AreEqual(-mixed[2 * i], (int)mixed[2 * i + 1]);
        }
        CollectionAssert.AreEqual(data[(1000 + 3840)..], tail[3840..]);
        queue.CloseFile();
        Assert.AreEqual(end, queue.NextByte);
        Assert.AreEqual(1024, queue.Read(tail, 0, tail.Length));
        queue.Clear();
    }

    [TestMethod]
    public void FailedJoinLeavesPreviewUntouched()
    {
        var queue = new MusicFlashPcmQueue();
        var bytes = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        Assert.IsTrue(queue.Append(bytes));
        using var mono = new RawSourceWaveStream(new MemoryStream(bytes), new WaveFormat(48000, 16, 1));
        using var wrong = new RawSourceWaveStream(new MemoryStream(new byte[96000]), queue.WaveFormat);
        Assert.IsFalse(queue.TrySwitch(mono, 0, bytes.Length));
        Assert.IsFalse(queue.TrySwitch(wrong, 0, bytes.Length));
        var copy = new byte[bytes.Length];
        Assert.AreEqual(copy.Length, queue.Read(copy, 0, copy.Length));
        CollectionAssert.AreEqual(bytes, copy);
        using var late = new RawSourceWaveStream(new MemoryStream(bytes), queue.WaveFormat);
        Assert.IsFalse(queue.TrySwitch(late, 0, bytes.Length));
    }

    [TestMethod]
    public Task FinishedMp3ContinuesSilentlyAtPreviewClockAndSupportsPlayerControls() => ScenarioNavigationTests.Sta(() => {
        var track = Example("flash-jpop", 1);
        var other = Example("flash-blues", 0);
        using var audio = new MusicAudioPlayer { Volume = 0 };
        using var player = new MusicPlayerControl(audio);
        var tracks = new MusicTracksControl();
        tracks.Selected += player.Select;
        using var preview = new MusicFlashPreview(player.Dispatcher, _ => { }, 0);
        using var listening = Listen(player, tracks, preview);
        var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".wav");
        try {
            MusicAudioRuntime.Default.DecodeAsync(track.Path!, temp, CancellationToken.None).GetAwaiter().GetResult();
            using var wave = new WaveFileReader(temp);
            var pcm = new byte[wave.Length];
            wave.ReadExactly(pcm);
            preview.BeginVariant(1); // Resume a job where the first take already exists.
            preview.Push(pcm, track.Duration.TotalSeconds, true);
            Pump(() => preview.AudibleVariant == 1 && preview.Position.TotalSeconds > .35);
            var heard = preview.Position;
            listening.Publish(other);
            listening.Publish(track);
            listening.Finish();
            Pump(() => player.IsPlaying);
            Assert.AreEqual(track, tracks.SelectedTrack);
            Assert.AreEqual(track, player.CurrentTrack);
            Assert.IsTrue(player.CanHighlightPlayback);
            Assert.IsTrue(player.PlaybackPosition >= heard);
            Assert.AreEqual(preview.Position.TotalSeconds, player.PlaybackPosition.TotalSeconds, .07);
            var attached = player.PlaybackPosition;
            Pump(() => player.PlaybackPosition > attached + TimeSpan.FromMilliseconds(150));
            var beforePause = player.PlaybackPosition;
            player.Pause();
            Assert.IsFalse(player.IsPlaying);
            Assert.AreEqual(beforePause.TotalSeconds, player.PlaybackPosition.TotalSeconds, .12);
            audio.Seek(TimeSpan.FromSeconds(15));
            audio.Toggle();
            Assert.IsTrue(player.IsPlaying);
            Assert.AreEqual(15d, player.PlaybackPosition.TotalSeconds, .2);
            player.Clear();
            Assert.IsFalse(audio.IsPlaying);
        }
        finally { File.Delete(temp); }
    });

    [TestMethod, DataRow(true), DataRow(false)]
    public Task ManualSelectionWinsAndDisabledPreviewNeverStarts(bool manual) => ScenarioNavigationTests.Sta(() => {
        var track = Example("flash-jpop", 0);
        var other = Example("flash-blues", 1);
        using var audio = new MusicAudioPlayer { Volume = 0 };
        using var player = new MusicPlayerControl(audio);
        var tracks = new MusicTracksControl();
        tracks.Selected += player.Select;
        using var preview = new MusicFlashPreview(player.Dispatcher, _ => { }, 0);
        using var listening = Listen(player, tracks, preview);
        listening.Enabled = manual;
        preview.BeginVariant(0);
        preview.Push(new byte[(int)(track.Duration.TotalSeconds * 192000)], track.Duration.TotalSeconds, true);
        if (manual) {
            Pump(() => preview.AudibleVariant == 0);
            tracks.AddTrack(other);
        }
        listening.Publish(track);
        listening.Finish();
        Pump(() => audio.IsReady);
        Assert.IsFalse(player.IsPlaying);
        Assert.IsNull(preview.AudibleVariant);
        Assert.AreEqual(manual ? other : track, player.CurrentTrack);
        Assert.AreEqual(player.CurrentTrack, tracks.SelectedTrack);
    });

    [TestMethod, DataRow(false), DataRow(true)]
    public Task QueuedTakesKeepTheirOwnClockEvenIfFirstFileCannotJoin(bool mismatch) => ScenarioNavigationTests.Sta(() => {
        var folder = Directory.CreateTempSubdirectory("FlashPlay-");
        try {
            using var audio = new MusicAudioPlayer { Volume = 0 };
            using var player = new MusicPlayerControl(audio);
            var tracks = new MusicTracksControl();
            tracks.Selected += player.Select;
            using var preview = new MusicFlashPreview(player.Dispatcher, _ => { }, 0);
            using var listening = Listen(player, tracks, preview);
            var first = Create(0, mismatch ? 3 : 2);
            var second = Create(1, 2);
            player.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.LoadedEvent));
            foreach (var index in new[] { 0, 1 }) {
                preview.BeginVariant(index);
                preview.Push(new byte[2 * 192000], 2, true);
            }
            Pump(() => preview.AudibleVariant == 0 && preview.Position.TotalSeconds > .15);
            listening.Publish(first);
            listening.Publish(second);
            listening.Finish();
            Pump(() => audio.IsReady);
            Assert.AreEqual(!mismatch, player.IsPlaying);
            Assert.AreEqual(first, player.CurrentTrack);
            Pump(() => player.CurrentTrack == second && player.IsPlaying);
            Assert.AreEqual(second, tracks.SelectedTrack);
            Assert.IsTrue(player.PlaybackPosition < TimeSpan.FromSeconds(1.5));
            if (mismatch) {
                audio.Seek(TimeSpan.FromSeconds(1));
                Assert.IsTrue(audio.IsPlaying);
                Assert.AreEqual(1d, audio.Position.TotalSeconds, .2);
            }
            Pump(() => !player.IsPlaying);
            Assert.AreEqual(TimeSpan.Zero, player.PlaybackPosition);
            player.Clear();

            MusicTrack Create(int index, int seconds) {
                var path = Path.Combine(folder.FullName, index + ".wav");
                var samples = new byte[seconds * 192000];
                using (var wav = new WaveFileWriter(path, new WaveFormat(48000, 16, 2)))
                    wav.Write(samples, 0, samples.Length);
                return new MusicTrack(path, index.ToString(), TimeSpan.FromSeconds(seconds), DateTime.Now)
                    { JobId = "job", Variant = index };
            }
        }
        finally { folder.Delete(true); }
    });

    private static MusicFlashListening Listen(MusicPlayerControl player, MusicTracksControl tracks, MusicFlashPreview preview)
    {
        var worker = new MusicFlashWorker("");
        var runner = new MusicGenerationRunner(MusicGenerationJobs.Default, worker);
        return new MusicFlashListening("job", worker, runner, player, tracks, preview) { Enabled = true };
    }

    private static MusicTrack Example(string id, int variant)
    {
        var example = MusicExamples.All.Single(x => x.Id == id);
        return new MusicTrack(example.Path, example.Title, TimeSpan.FromSeconds(example.DurationSeconds), DateTime.Now)
            { JobId = "job", Variant = variant };
    }

    private static void Pump(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var deadline = DateTime.UtcNow.AddSeconds(12);
        var clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
        clock.Tick += (_, _) => { if (done() || DateTime.UtcNow >= deadline) frame.Continue = false; };
        clock.Start();
        try { Dispatcher.PushFrame(frame); } finally { clock.Stop(); }
        Assert.IsTrue(done(), "Timed out waiting for audio.");
    }
}
