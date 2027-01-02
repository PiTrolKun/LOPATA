using System.Diagnostics;
using System.IO;
using AIHub.Models;
using AIHub.Services.Reports;

namespace AIHub.Services.Diagnostics;

// Resume at the durable PCM checkpoint. Only the acoustic model is simulated.
internal static class MusicKaraokeStand
{
    internal const string Code = "MUSIC-01@1";

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        Lopata.Updates.SafeUpdatePath.RejectLinks(run.Folder);
        if (Directory.Exists(run.Folder) || File.Exists(run.Folder)) run.Unavailable("Mismatch");
        Directory.CreateDirectory(run.Folder);
        using var storage = ManagedWorkStorage.Use(new(run.Folder, () => new() { Locations = [new() { Path = run.Folder }] }));
        using var privacy = ReportEvents.Enter(new() { Kind = Code, Title = Code, Private = true }, () => 0);
        var pcm = AudioStand.Samples();
        var source = Path.Combine(run.Folder, "signal.wav");
        MusicPcm16.Write(source, pcm);
        run.Hash("pcm", StandRecipe.Hash(pcm));
        run.Hash("wav", await MusicOutputPublisher.HashAsync(source, token));
        if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
        run.Pass("prepare");

        run.Begin("MusicExit");
        using (var registry = new OwnedProcessRegistry())
        foreach (var expected in new[] { 0, 5 })
        {
            token.ThrowIfCancellationRequested();
            using var process = registry.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"))
            {
                UseShellExecute = false, WorkingDirectory = Environment.SystemDirectory,
                ArgumentList = { "/d", "/c", "exit", "/b", expected == 0 ? "0" : "5" }
            }, Code);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(10));
            try { await process.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { run.Fail("MusicExit"); }
            var actual = MusicWorkerExit.Read(process, Code);
            run.Metric(expected == 0 ? "exit_success" : "exit_failure", actual);
            if (actual != expected) run.Fail("MusicExit");
        }
        run.Pass("MusicExit");

        await CheckTrackAsync(run, source, pcm, true, token);
        await CheckTrackAsync(run, source, pcm, false, token);
    }

    private static async Task CheckTrackAsync(StandRun run, string source, byte[] pcm, bool recover, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var step = recover ? "MusicRetry" : "MusicUnavailable";
        var expected = recover ? MusicKaraokeReadiness.Ready : MusicKaraokeReadiness.Unavailable;
        run.Begin(step);
        var folder = Directory.CreateDirectory(Path.Combine(run.Folder, step)).FullName;
        var jobs = new MusicGenerationJobs(folder);
        var id = recover ? "00000000000000000000000000000001" : "00000000000000000000000000000002";
        var checkpoint = jobs.StagePath(id, ".wav");
        File.Copy(source, checkpoint);
        var path = Path.Combine(folder, "track.wav");
        var variant = new MusicGenerationVariant(1, 1, path)
            { AudioFile = checkpoint, AudioHash = AudioStand.WaveHash, DurationSeconds = 1 };
        var job = new MusicGenerationJob(id, folder, folder, Code, "test", "Test", 1, DateTime.UnixEpoch, [variant]);
        job.Expert.Values["cot"] = 2; // The plan and synthesis steps are already complete.
        jobs.Save(job);

        var delivered = new List<MusicTrack>();
        var sync = new Alignment(jobs, recover, () => delivered.Count);
        var runner = new MusicGenerationRunner(jobs, new NoModel(), synchronizeLyrics:
            (current, index, ct) => MusicGenerationRunner.PrepareKaraokeAsync(jobs, sync, current, index, ct));
        runner.TrackReady += delivered.Add;
        await runner.RunAsync(id, token);

        var stored = await MusicOutputPublisher.VerifyCompletedAsync(jobs, id, 0, token);
        var visible = jobs.Tracks(id);
        var differences = AudioStand.DifferentFrames(pcm, MusicPcm16.Read(path));
        var timing = await MusicLyricsTimingMetadata.ReadVerifiedAsync(path, token);
        run.Metric(step + ".attempts", sync.Attempts);
        run.Metric(step + ".hidden", sync.Hidden);
        run.Metric(step + ".delivered", delivered.Count);
        run.Metric(step + ".timed", timing?.HasPlaybackTiming == true ? 1 : 0);
        run.Metric(step + ".pcm_changed", differences);
        if (sync.Attempts != 2 || sync.Hidden != 2 || differences != 0 ||
            stored.Variants[0].KaraokeReadiness != expected || visible.Count != 1 || delivered.Count != 1 ||
            visible[0].KaraokeReadiness != expected || delivered[0].KaraokeReadiness != expected ||
            delivered[0].Path != path || (timing?.HasPlaybackTiming == true) != recover)
            run.Fail("MusicKaraoke");
        run.Pass(step);
    }

    private sealed class Alignment(MusicGenerationJobs jobs, bool recover, Func<int> delivered) : IMusicLyricsSynchronization
    {
        internal int Attempts { get; private set; }
        internal int Hidden { get; private set; }
        public event Action<string>? Log { add { } remove { } }
        public Task<MusicTimedLyrics?> ReadAsync(MusicGenerationJob job, int index, CancellationToken token)
            => new MusicLyricsTimingStore(jobs).ReadAsync(job, index, token);

        public async Task<MusicTimedLyrics?> SynchronizeAsync(string jobId, int index, CancellationToken token)
        {
            var job = await MusicOutputPublisher.VerifyCompletedAsync(jobs, jobId, index, token);
            var variant = job.Variants[index];
            if (variant.KaraokeReadiness == MusicKaraokeReadiness.Pending && !MusicGenerationJobs.ResultVisible(variant)
                && jobs.Tracks(jobId).Count == 0 && delivered() == 0) Hidden++;
            if (++Attempts == 1 || !recover) throw new MusicLyricsWorkerException(1, true);
            var timing = new MusicTimedLyrics
            {
                JobId = jobId, Variant = index, SourceLyrics = job.Lyrics, LyricsHash = MusicTimedLyrics.HashLyrics(job.Lyrics),
                AudioPayloadHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(variant.ResultPath, token),
                DurationSeconds = 1, Provider = "diagnostics", ProviderVersion = "1", CreatedAtUtc = DateTimeOffset.UnixEpoch,
                Lines = [new(0, job.Lyrics.Length, .1, .8)]
            };
            await new MusicLyricsTimingStore(jobs).PublishAsync(jobId, index, timing, token);
            return timing;
        }
    }

    private sealed class NoModel : IMusicYueWorker
    {
        public event Action<string>? Log { add { } remove { } }
        public Task PlanAsync(string model, MusicYueRequest request, string requestPath, string planPath, CancellationToken token)
            => throw new StandFailure("MusicKaraoke");
        public Task SynthesizeAsync(string model, string decoder, MusicYueRequest request, string requestPath,
            string outputPath, CancellationToken token) => throw new StandFailure("MusicKaraoke");
    }
}
