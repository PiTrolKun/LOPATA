using System.IO;
using AIHub.Services.SongClip;

namespace AIHub.Services.Diagnostics;

internal static class StandService
{
    internal const string LegacySuite = "ALL@1";
    internal const string PreviousSuite = "ALL@2";
    internal const string FitSuite = "ALL@3";
    internal const string PoseSuite = "ALL@4";
    internal const string SketchSuite = "ALL@5";
    internal const string ContactsSuite = "ALL@6";
    internal const string AdvisorSuite = "ALL@7";
    internal const string FormSuite = "ALL@8";
    internal const string ReportsSuite = "ALL@9";
    internal const string Suite = "ALL@10";
    private static readonly StandCase[] Legacy =
    [
        new("CLIP-02@1", "Stand.Materials", ["prepare", "reopen", "navigate", "validate"]),
        new("AUDIO-01@1", "Stand.Audio", ["prepare", "encode", "validate"]),
        new("CLIP-01@1", "Stand.Clip", ["prepare", "render", "validate", "resume"])
    ];
    private static readonly StandCase Character = new(CharacterStand.Code, "Stand.ThreeD",
        ["prepare", "shape", "render", "validate"]);
    private static readonly StandCase Fit = new(CharacterFitStand.Code, "Stand.ThreeDFit",
        ["prepare", "fit", "validate"]);
    private static readonly StandCase Pose = new(CharacterPoseStand.Code, "Stand.ThreeDPose",
        ["prepare", "pose", "validate"]);
    private static readonly StandCase Sketch = new(CharacterSketchStand.Code, "Stand.ThreeDSketch",
        ["prepare", "sketch", "validate"]);
    private static readonly StandCase Contacts = new(CharacterContactsStand.Code, "Stand.ThreeDContacts",
        ["prepare", "contacts", "validate"]);
    private static readonly StandCase Advisor = new(CharacterAdvisorStand.Code, "Stand.ThreeDAdvisor",
        ["prepare", "advisor", "validate"]);
    private static readonly StandCase Form = new(CharacterFormStand.Code, "Stand.ThreeDForm", ["prepare", "form", "validate"]);
    private static readonly StandCase[] Previous = [Legacy[0], Legacy[1], Character, Legacy[2]];
    private static readonly StandCase[] WithFit = [Legacy[0], Legacy[1], Fit, Character, Legacy[2]];
    private static readonly StandCase[] WithPose = [Legacy[0], Legacy[1], Fit, Pose, Character, Legacy[2]];
    private static readonly StandCase[] WithSketch = [Legacy[0], Legacy[1], Fit, Pose, Sketch, Character, Legacy[2]];
    private static readonly StandCase[] WithContacts = [Legacy[0], Legacy[1], Fit, Pose, Sketch, Contacts, Character, Legacy[2]];
    private static readonly StandCase[] WithAdvisor = [Legacy[0], Legacy[1], Fit, Pose, Sketch, Contacts, Advisor, Character, Legacy[2]];
    private static readonly StandCase[] WithForm = [Legacy[0], Legacy[1], Fit, Pose, Sketch, Contacts, Advisor, Form, Character, Legacy[2]];
    private static readonly StandCase Stop = new(StopStand.Code, "Stand.Stop", ["StopFixture","StopWorkers","StopResume"]);
    private static readonly StandCase Reports = new(ReportsStand.Code, "Stand.Reports", ["prepare","validate"]);
    private static readonly StandCase Music = new(MusicKaraokeStand.Code, "Stand.Karaoke",
        ["prepare", "MusicExit", "MusicRetry", "MusicUnavailable"]);
    private static readonly StandCase[] WithReports = [Stop, Reports, .. WithForm];
    private static readonly StandCase[] Ordered = [Stop, Reports, Music, .. WithForm];
    internal static IReadOnlyList<StandCase> SuiteCases => Ordered;
    internal static IReadOnlyList<StandCase> Cases { get; } =
        [Legacy[2], Legacy[0], Legacy[1], Character, Fit, Pose, Sketch, Contacts, Advisor, Form, Stop, Reports, Music,
         new(Suite, "Stand.All", Ordered.SelectMany(c => c.Steps).ToArray()),
         new(ReportsSuite, "Stand.WithReports", WithReports.SelectMany(c => c.Steps).ToArray()),
         new(FormSuite, "Stand.WithForm", WithForm.SelectMany(c => c.Steps).ToArray()),
         new(AdvisorSuite, "Stand.WithAdvisor", WithAdvisor.SelectMany(c => c.Steps).ToArray()),
         new(ContactsSuite, "Stand.WithContacts", WithContacts.SelectMany(c => c.Steps).ToArray()),
         new(SketchSuite, "Stand.WithSketch", WithSketch.SelectMany(c => c.Steps).ToArray()),
         new(PoseSuite, "Stand.WithPose", WithPose.SelectMany(c => c.Steps).ToArray()),
         new(FitSuite, "Stand.WithFit", WithFit.SelectMany(c => c.Steps).ToArray()),
         new(PreviousSuite, "Stand.Previous", Previous.SelectMany(c => c.Steps).ToArray()),
         new(LegacySuite, "Stand.Legacy", Legacy.SelectMany(c => c.Steps).ToArray())];

    internal static StandCase[] Groups(StandCase selected) => selected.Code switch
    {
        Suite => Ordered,
        ReportsSuite => WithReports,
        FormSuite => WithForm,
        AdvisorSuite => WithAdvisor,
        ContactsSuite => WithContacts,
        SketchSuite => WithSketch,
        PoseSuite => WithPose,
        FitSuite => WithFit,
        PreviousSuite => Previous,
        LegacySuite => Legacy,
        _ => [selected]
    };

    private static string Store => Path.Combine(AppDataPaths.BaseDirectory, "Diagnostics", "Stand");
    internal static IReadOnlyList<StandResult> History() => StandJournal.ReadHistory(Store);
    internal static Task ExportAsync(StandResult result, string destination, CancellationToken token) =>
        StandJournal.ExportAsync(Store, result, destination, token);

    internal static async Task<StandResult> RunAsync(string code, string modelsRoot, int connections,
        IProgress<StandProgress>? progress, CancellationToken token)
    {
        using var settings = ManagedWorkStorage.Current.PinSettings();
        return await RunAtAsync(code, modelsRoot, connections, progress, token, Store,
            ManagedWorkStorage.Current.ScratchRoot(Path.Combine("Diagnostics", "Stand")));
    }

    private static Task Execute(StandRun run, string code, CancellationToken token) => code switch
    {
        "CLIP-01@1" => ClipStand.RunAsync(run, token),
        "CLIP-02@1" => MaterialsStand.RunAsync(run, token),
        "AUDIO-01@1" => AudioStand.RunAsync(run, token),
        StopStand.Code => StopStand.RunAsync(run, token),
        ReportsStand.Code => ReportsStand.RunAsync(run, token),
        MusicKaraokeStand.Code => MusicKaraokeStand.RunAsync(run, token),
        CharacterStand.Code => CharacterStand.RunAsync(run, token),
        CharacterFitStand.Code => CharacterFitStand.RunAsync(run, token),
        CharacterPoseStand.Code => CharacterPoseStand.RunAsync(run, token),
        CharacterSketchStand.Code => CharacterSketchStand.RunAsync(run, token),
        CharacterContactsStand.Code => CharacterContactsStand.RunAsync(run, token),
        CharacterFormStand.Code => CharacterFormStand.RunAsync(run, token),
        CharacterAdvisorStand.Code => CharacterAdvisorStand.RunAsync(run, token),
        _ => throw new StandFailure("Mismatch", true)
    };

    private sealed class AggregateProgress(IProgress<StandProgress>? target, int offset,
        int length, int total) : IProgress<StandProgress>
    {
        public void Report(StandProgress value) =>
            target?.Report(value with { Value = (offset + length * value.Value) / total });
    }

    internal static async Task<StandResult> RunAtAsync(string code, string modelsRoot, int connections,
        IProgress<StandProgress>? progress, CancellationToken token, string store, string scratch,
        Func<StandRun, string, CancellationToken, Task>? handler = null)
    {
        var selected = Cases.Single(c => c.Code == code);
        var cases = Groups(selected);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token, ApplicationBackgroundOperations.ExitToken);
        using var journal = new StandJournal(store, code, cases);
        var folder = Path.Combine(Path.GetFullPath(scratch), journal.Id);
        StandRun? run = null;
        var status = "passed";
        string? reason = null;
        var ownsFolder = false;
        IDisposable? lease = null;
        FileStream? guard = null;
        StandResult result;
        try
        {
            var blocked = false;
            try
            {
                guard = new FileStream(Path.Combine(store, "running.lock"), FileMode.OpenOrCreate,
                    FileAccess.Write, FileShare.None);
                lease = ApplicationBackgroundOperations.Current?.BeginAuxiliary("Stand.Busy", lifetime);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            { blocked = true; }
            await journal.InventoryAsync().ConfigureAwait(false);
            lifetime.Token.ThrowIfCancellationRequested();
            if (blocked) throw new StandFailure("Busy", true);

            if (Directory.Exists(folder) || File.Exists(folder)) throw new StandFailure("Mismatch", true);
            Directory.CreateDirectory(folder);
            ownsFolder = true;
            var offset = 0;
            foreach (var test in cases)
            {
                lifetime.Token.ThrowIfCancellationRequested();
                var reporter = new AggregateProgress(progress, offset, test.Steps.Length, selected.Steps.Length);
                run = new StandRun(test, Path.Combine(folder, test.Code.Split('@')[0]), modelsRoot, connections, reporter)
                    { Record = journal.Record };
                await (handler ?? Execute)(run, test.Code, lifetime.Token).ConfigureAwait(false);
                lifetime.Token.ThrowIfCancellationRequested();
                if (run.Passed != test.Steps.Length) run.Fail("UnverifiedStep");
                if (!StandRecipe.MatchesInputs(test.Code, run.Hashes)) run.Unavailable("Mismatch");
                offset += run.Passed;
            }
        }
        // A stopped child can report a pipe error or an exit code before its worker observes cancellation.
        catch (Exception) when (lifetime.IsCancellationRequested)
        { status = "cancelled"; reason = "Cancelled"; }
        catch (StandFailure error) { status = error.Unavailable ? "mismatch" : "failed"; reason = error.Code; }
        catch (Exception error)
        {
            status = "failed";
            reason = "Failure";
            journal.Record(code, run?.Step, run?.Attempt ?? 1, "metric", "error_hresult", error.HResult, null);
        }
        finally
        {
            try
            {
                if (reason != null) journal.Stop(status, reason);
                var cleaned = true;
                if (ownsFolder)
                {
                    try
                    {
                        if (File.GetAttributes(folder).HasFlag(FileAttributes.ReparsePoint)) cleaned = false;
                        else Directory.Delete(folder, recursive: true);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException) { cleaned = false; }
                }
                journal.Record(code, null, 1, "cleanup", "clean", cleaned ? 1 : 0, null);
                if (!cleaned && reason == null)
                {
                    status = "failed";
                    reason = "Cleanup";
                    journal.Stop(status, reason);
                }
                // STOP and application exit must wait for the final report as well as scratch cleanup.
                result = journal.Finish(status, reason);
            }
            finally
            {
                try { guard?.Dispose(); }
                finally { lease?.Dispose(); }
            }
        }
        return result;
    }
}
