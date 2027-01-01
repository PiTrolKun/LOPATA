using System.Diagnostics;
using AIHub.Services;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class AudioStandTests
{
    private static StandCase AudioCase => StandService.Cases.Single(test => test.Code == "AUDIO-01@1");

    [TestMethod]
    public async Task ProductionFlacRoundTripChecksEverySampleAndKeepsStateLocal()
    {
        using var files = new MusicProjectTests.Files();
        var root = Directory.CreateDirectory(Path.Combine(files.Root, "проверка с пробелами")).FullName;
        var modelFolder = Path.Combine(files.Root, "unused-models");
        var outer = Path.Combine(files.Root, "outside-audit");
        using var audit = ComponentAudit.UseTestStore(outer, enabled: false);
        var priorStorage = ManagedWorkStorage.Current;
        var steps = new List<string>();
        var run = new StandRun(AudioCase, root, modelFolder, 1)
        {
            Record = (_, step, _, kind, _, _, _) => {
                if (kind == "passed") steps.Add(step!);
            }
        };
        var elapsed = Stopwatch.StartNew();
        await AudioStand.RunAsync(run, default);
        elapsed.Stop();
        var outputBytes = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Sum(path => new FileInfo(path).Length);
        Console.WriteLine($"AUDIO-01@1 ms={elapsed.ElapsedMilliseconds} files_bytes={outputBytes} flac={run.Hashes["flac"]}");
        CollectionAssert.AreEqual(new[] { "prepare", "encode", "validate" }, steps);
        Assert.AreEqual(3, run.Passed);
        Assert.IsNull(run.Step);
        Assert.AreEqual(1, run.Attempt);
        Assert.AreEqual(AudioStand.WaveHash, run.Hashes["wav"]);
        Assert.AreEqual(AudioStand.CoverHash, run.Hashes["cover"]);
        Assert.AreEqual(AudioStand.ManifestHash, run.Hashes["manifest"]);
        Assert.AreEqual(AudioStand.PcmHash, run.Hashes["pcm"]);
        Assert.AreEqual(AudioStand.PcmHash, run.Hashes["decoded"]);
        Assert.AreEqual(48_000L, run.Metrics["decoded_frames"]);
        Assert.AreEqual(0L, run.Metrics["mismatches"]);
        Assert.IsLessThan(AudioStand.RequiredSpace, outputBytes);
        Assert.IsFalse(Directory.Exists(modelFolder));
        Assert.AreEqual(0L, run.Metrics["components.full_audit"]);
        Assert.AreSame(priorStorage, ManagedWorkStorage.Current);
        Assert.AreEqual(outer, ComponentAudit.StoreDirectory);
        var stale = new StandRun(AudioCase, root, modelFolder, 1);
        var failure = await Assert.ThrowsAsync<StandFailure>(() => AudioStand.RunAsync(stale, default));
        Assert.IsTrue(failure.Unavailable);
        Assert.AreEqual("audio.stale", failure.Code);
        Assert.AreEqual(0, stale.Passed);
    }

    [TestMethod]
    public async Task CancellationAfterPreparationDoesNotRunEncoder()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        using var cancel = new CancellationTokenSource();
        var run = new StandRun(AudioCase, files.Root, "", 1) {
            Record = (_, step, _, kind, _, _, _) => {
                if (step == "prepare" && kind == "passed") cancel.Cancel();
            }
        };
        await Assert.ThrowsAsync<OperationCanceledException>(() => AudioStand.RunAsync(run, cancel.Token));
        Assert.AreEqual(1, run.Passed);
        Assert.IsEmpty(Directory.GetFiles(files.Root, "*.flac", SearchOption.AllDirectories));
    }

    [TestMethod]
    public async Task ChangedOutputBetweenStepsCannotPassByProbingOnlyTheHeader()
    {
        using var files = new MusicProjectTests.Files();
        Directory.CreateDirectory(files.Root);
        var run = new StandRun(AudioCase, files.Root, "", 1) {
            Record = (_, step, _, kind, _, _, _) => {
                if (step != "validate" || kind != "started") return;
                var path = Directory.GetFiles(files.Root, "*.flac", SearchOption.AllDirectories).Single();
                using var output = File.OpenWrite(path);
                output.SetLength(output.Length - 4096);
            }
        };
        var failure = await Assert.ThrowsAsync<StandFailure>(() => AudioStand.RunAsync(run, default));
        Assert.IsFalse(failure.Unavailable);
        Assert.AreEqual("validate", run.Step);
        Assert.AreEqual(2, run.Passed);
    }

    [TestMethod]
    public void ComparisonRejectsSingleChannelDamageAndMissingOrRepeatedTail()
    {
        byte[] expected = [1, 2, 3, 4, 5, 6, 7, 8];
        Assert.AreEqual(0, AudioStand.DifferentFrames(expected, expected));
        Assert.AreEqual(1, AudioStand.DifferentFrames(expected, [1, 2, 3, 4, 5, 6, 7, 0]));
        Assert.AreEqual(1, AudioStand.DifferentFrames(expected, expected.AsSpan(0, 4)));
        Assert.AreEqual(1, AudioStand.DifferentFrames(expected, [.. expected, 5, 6, 7, 8]));
        Assert.Throws<InvalidDataException>(() => AudioStand.DifferentFrames(expected, [1, 2, 3]));
    }
}
