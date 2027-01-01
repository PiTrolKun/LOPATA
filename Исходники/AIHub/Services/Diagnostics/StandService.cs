using System.IO;
using AIHub.Services.SongClip;

namespace AIHub.Services.Diagnostics;

internal static class StandService
{
    internal const string Suite = "ALL@1";
    private static readonly StandCase[] Ordered =
    [
        new("CLIP-02@1", "Stand.Materials", ["prepare", "reopen", "navigate", "validate"]),
        new("AUDIO-01@1", "Stand.Audio", ["prepare", "encode", "validate"]),
        new("CLIP-01@1", "Stand.Clip", ["prepare", "render", "validate", "resume"])
    ];
    internal static IReadOnlyList<StandCase> SuiteCases => Ordered;
    internal static IReadOnlyList<StandCase> Cases { get; } =
        [Ordered[2], Ordered[0], Ordered[1], new(Suite, "Stand.All", Ordered.SelectMany(c => c.Steps).ToArray())];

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
        StandCase[] cases = code == Suite ? Ordered : [selected];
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
