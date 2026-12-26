using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipReferenceVisionJobTests
{
    private sealed class Fixture : IDisposable
    {
        private readonly MusicProjectTests.Files _files = new();
        private readonly BackgroundOperationController? _previous = ApplicationBackgroundOperations.Current;
        private readonly CancellationToken _lifetime = ApplicationBackgroundOperations.ExitToken;

        internal readonly SongClipProject Project = SongClipProject.CreateDraft();
        internal readonly SongClipReference Card = SongClipDirectionReference.Create("attachments/one.png",
            "Исполнитель песни, гитарист.", new() { Layout = "views", Views = 5, Role = "leadVocal", CanPlay = true,
                Gender = "male", Fidelity = "strict", Notes = "Сохранить жилет" });
        internal readonly BackgroundOperationStore Queue;
        internal readonly SongClipStore Projects;
        internal readonly ManagedModelLibraryStore Models;
        internal readonly string PathToImage;
        internal BackgroundOperationController Background => ApplicationBackgroundOperations.Current!;
        internal SongClipReference Saved => Projects.Load(Project.Id).References!.Single();
        internal int Calls, Commits, Releases;

        internal Fixture()
        {
            Projects = new(Path.Combine(_files.Root, "projects"));
            Models = new(Path.Combine(_files.Root, "models"));
            Queue = new(Path.Combine(_files.Root, "queue", "state.json"));
            Restart();
            Project.NewDirection = Project.DirectionLocked = true;
            Project.Reference = Card.File;
            Project.References = [Card];
            PathToImage = Projects.Resolve(Project.Id, Card.File);
            Directory.CreateDirectory(Path.GetDirectoryName(PathToImage)!);
            File.WriteAllText(PathToImage, "input");
            Projects.Save(Project);
        }

        internal void Restart(CancellationToken lifetime = default)
        {
            ApplicationBackgroundOperations.ExitToken = lifetime;
            ApplicationBackgroundOperations.Current = new(Queue);
            Background.Register(SongClipReferenceVisionJob.Kind, (state, token) => Run(state, token));
            Background.Load();
        }

        internal Task<BackgroundOperationState> Start() =>
            SongClipReferenceVisionJob.StartAsync(Projects, Project.Id, Card, true, "Reference", default);

        internal Task<SongClipReference> Run(BackgroundOperationState state, CancellationToken token = default,
            TaskCompletionSource? started = null) =>
            SongClipReferenceVisionJob.RunAsync(state, Projects, Models, reference =>
            {
                Commits++;
                Project.References = [reference];
                SongClipDirectionReference.SaveEvidence(Projects, Project.Id, reference);
                Projects.Save(Project);
            }, token, async (input, file, store, russian, attempt) =>
            {
                if (input != Card || file != PathToImage || store != Models || !russian || !Background.IsInOperationScope)
                    throw new InvalidOperationException("Wrong job");
                Calls++;
                if (started is not null && Calls == 1)
                {
                    started.TrySetResult();
                    try { await Task.Delay(Timeout.Infinite, attempt); }
                    finally { Releases++; }
                }
                return Answer(state);
            });

        internal SongClipDirectionReading Answer(BackgroundOperationState state) =>
            SongClipDirectionReference.ReadVision(
                """{"visible":"Жилет","details":"Шнуровка","possible":"Развязать","unknown":"Материал"}""",
                Card, SongClipReferenceVisionJob.Read(state).SourceHash);

        public void Dispose()
        {
            ApplicationBackgroundOperations.Current = _previous;
            ApplicationBackgroundOperations.ExitToken = _lifetime;
            _files.Dispose();
        }
    }

    [TestMethod]
    public async Task DeclinedConsentKeepsCardWithoutRestartingAnalysis()
    {
        using var f = new Fixture();
        var job = await f.Start();
        await Assert.ThrowsAsync<OperationCanceledException>(() => SongClipReferenceVisionJob.RunAsync(
            job, f.Projects, f.Models, _ => f.Commits++, default, (_, _, _, _, attempt) =>
                throw new OperationCanceledException("Component acknowledgement declined.", attempt)));
        Assert.AreEqual(0, f.Commits);
        Assert.AreEqual(f.Card, f.Saved);
        Assert.IsFalse(f.Background.HasPending);
        Assert.AreEqual(BackgroundOperationPhase.Canceled, f.Queue.Load()!.Phase);
    }

    [TestMethod]
    public async Task StopLeavesOriginalCardAndNoPendingAnalysis()
    {
        using var f = new Fixture();
        var job = await f.Start();
        using var stop = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = f.Run(job, stop.Token, started);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        stop.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => run);
        Assert.AreEqual(1, f.Releases);
        Assert.AreEqual(0, f.Commits);
        Assert.AreEqual(f.Card, f.Saved);
        Assert.IsFalse(f.Background.HasPending);
        Assert.AreEqual(BackgroundOperationPhase.Canceled, f.Queue.Load()!.Phase);
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task PauseRetiresAndResumeRepeatsOnlyUnfinishedStage(bool restart)
    {
        using var f = new Fixture();
        using var exit = new CancellationTokenSource();
        f.Restart(exit.Token);
        var job = await f.Start();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var run = f.Run(job, started: started);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await f.Background.PauseAsync(job.Id).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(1, f.Releases);
        Assert.AreEqual(BackgroundOperationPhase.Paused, f.Background.State!.Phase);
        Assert.AreEqual(f.Card, f.Saved);
        if (restart)
        {
            f.Background.CheckpointForExit();
            exit.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => run);
            f.Restart();
            Assert.IsTrue(f.Background.CanRestore);
        }
        await f.Background.ResumeAsync(job.Id, default);
        if (!restart) await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.AreEqual(2, f.Calls);
        Assert.AreEqual(1, f.Commits);
        Assert.AreEqual(f.Saved, SongClipReferenceVisionJob.Result(f.Background.LoadResult(job.Id)!));
        Assert.AreEqual("Жилет", SongClipDirectionReference.Active(f.Saved)!.Visible);
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task AcceptedAnswerSurvivesRestartBeforeAndAfterCommit(bool committed)
    {
        using var f = new Fixture();
        var job = await f.Start();
        var reading = f.Answer(job);
        job = job with { Phase = BackgroundOperationPhase.Paused, UserPaused = true,
            Checkpoint = JsonSerializer.SerializeToElement(reading), ElapsedSeconds = 76 };
        f.Queue.Operation(job.Id).Save(job);
        if (committed)
        {
            f.Project.References = [f.Card with { Direction = f.Card.Direction! with { Reading = reading } }];
            f.Projects.Save(f.Project);
        }
        f.Restart();
        await f.Background.ResumeAsync(job.Id, default);
        Assert.AreEqual(0, f.Calls);
        Assert.AreEqual(committed ? 0 : 1, f.Commits);
        Assert.AreEqual(reading, f.Saved.Direction!.Reading);
        Assert.AreEqual(job.Id, f.Background.State!.Notice!.Id);
        Assert.AreEqual(f.Saved, SongClipReferenceVisionJob.Result(f.Background.LoadResult(job.Id)!));
    }

    [TestMethod, DataRow("LetItOut.RamRequired"), DataRow("SongClip.DirRef.MemoryChanged"), DataRow("LetItOut.VramChanged")]
    public async Task MemoryRefusalReleasesQueueAndKeepsManualCard(string reason)
    {
        using var f = new Fixture();
        var job = await f.Start();
        var failure = await Assert.ThrowsAsync<BackgroundOperationFailedException>(() =>
            SongClipReferenceVisionJob.RunAsync(job, f.Projects, f.Models, _ => f.Commits++, default,
                (_, _, _, _, _) => throw new LetItOutMemoryException(reason)));
        Assert.IsInstanceOfType<LetItOutMemoryException>(failure.InnerException);
        Assert.AreEqual(reason, failure.Message);
        Assert.AreEqual(0, f.Commits);
        Assert.AreEqual(f.Card, f.Saved);
        Assert.IsFalse(f.Background.BlocksNewWork);
        f.Restart();
        Assert.IsFalse(f.Background.HasPending);
        await f.Run(await f.Start());
        Assert.AreEqual(1, f.Commits);
        Assert.IsNotNull(f.Saved.Direction!.Reading);
    }

    [TestMethod]
    public async Task LegacyMemoryFailureWaitsForExplicitResumeAndReusesTheSavedCard()
    {
        using var f = new Fixture();
        var state = await f.Start();
        var job = SongClipReferenceVisionJob.Read(state);
        // Earlier versions let the memory exception reach the controller unwrapped.
        await Assert.ThrowsAsync<LetItOutMemoryException>(() =>
            ApplicationBackgroundOperations.RunAsync<SongClipReference>(state.Kind, state.Title, job.ProjectId, job,
                _ => throw new LetItOutMemoryException("LetItOut.RamRequired"), default, state));
        Assert.AreEqual(BackgroundOperationPhase.Waiting, f.Background.State!.Phase);
        Assert.IsTrue(f.Background.State.RequiresDecision);
        f.Restart();
        Assert.IsTrue(f.Background.CanRestore);
        Assert.AreEqual(f.Card, f.Saved);
        Assert.AreEqual(0, f.Calls);
        await f.Background.ResumeAsync(state.Id, default);
        Assert.AreEqual(1, f.Calls);
        Assert.AreEqual(1, f.Commits);
        Assert.IsFalse(f.Background.BlocksNewWork);
        Assert.AreEqual(f.Saved, SongClipReferenceVisionJob.Result(f.Background.LoadResult(state.Id)!));
    }

    [TestMethod, DataRow(false), DataRow(true)]
    public async Task ChangedImageOrUserDraftRejectsStaleCheckpoint(bool image)
    {
        using var f = new Fixture();
        var job = await f.Start();
        job = job with { Checkpoint = JsonSerializer.SerializeToElement(f.Answer(job)) };
        if (image) File.WriteAllText(f.PathToImage, "changed");
        else
        {
            f.Project.References = [f.Card with { Description = "Другой персонаж" }];
            f.Projects.Save(f.Project);
        }
        await Assert.ThrowsAsync<BackgroundOperationFailedException>(() => f.Run(job));
        Assert.AreEqual(0, f.Calls + f.Commits);
        Assert.AreEqual(f.Project.References!.Single(), f.Saved);
        Assert.IsFalse(f.Background.HasPending);
    }
}
