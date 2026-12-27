using System.IO;
using System.Text.Json.Serialization;
using AIHub.Models;

namespace AIHub.Services.SongClip;

internal sealed record SongClipRunInfo(string Id, string State, DateTimeOffset StartedUtc,
    string? Version, string? Computer, string Model, string? Mode, string? Profile, int? Resolution);

internal sealed partial class SongClipProject
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int LibraryVersion { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Hidden { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SongClipRunInfo? LastRun { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IntermediateExportId { get; set; }

    internal void RecordRun(SongClipAttempt attempt, string state)
    {
        if (attempt.ProjectId != Id) throw new InvalidDataException("SongClip.SnapshotMismatch");
        var deno = attempt.Settings.Deno;
        var local = state == "running" || state == "ready";
        var prior = LastRun?.Id == attempt.Id ? LastRun : null;
        LastRun = new(attempt.Id, state, prior?.StartedUtc ?? DateTimeOffset.UtcNow,
            local ? MusicSongMetadata.AppVersion : prior?.Version,
            local ? Environment.MachineName : prior?.Computer,
            attempt.Model, attempt.Settings.Motion.Mode, deno?.UltraProfile,
            deno is null ? null : Math.Min(deno.Width, deno.Height));
    }

    internal void MarkExported(string id, bool intermediate)
    {
        if (intermediate) IntermediateExportId = id;
        else
        {
            var index = Results.FindIndex(result => result.Id == id);
            if (index < 0) throw new InvalidDataException("SongClip.SnapshotMismatch");
            Results[index] = Results[index] with { ExportedUtc = DateTimeOffset.UtcNow };
        }
    }
}

internal enum ClipLibraryStatus { Draft, Running, Paused, Stopped, Failed, Ready, Completed }

internal sealed record SongClipLibraryEntry(SongClipProject Project, ClipLibraryStatus Status, SongClipRunInfo? Run,
    SongClipResult? Result, bool Protected, bool Intermediate)
{
    internal bool LegacyExport => Status == ClipLibraryStatus.Ready && Result?.GeneratedWith == null;

    internal static BackgroundOperationState? Operation(string id, BackgroundOperationController? controller = null)
    {
        controller ??= ApplicationBackgroundOperations.Current;
        if (controller is null) return null;
        return new[] { SongClipAttempt.Kind, H3MusicRunner.Kind, InfiniteTalkRunner.Kind,
            SongClipScreenwriter.Kind, SongClipReferenceVisionJob.Kind }
            .SelectMany(kind => controller.FindOperations(kind, id))
            .MaxBy(op => (IsWriting(op), op.UpdatedUtc));
    }

    private static bool IsWriting(BackgroundOperationState? op) =>
        op?.Phase is BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing or BackgroundOperationPhase.Countdown;
    internal static bool Writing(string id, BackgroundOperationController? controller = null) => IsWriting(Operation(id, controller));

    internal static SongClipLibraryEntry Describe(SongClipProject project, BackgroundOperationState? operation = null)
    {
        var result = project.Results.MaxBy(item => item.CreatedUtc);
        var run = project.LastRun;
        bool pending = project.PendingAttemptId.Length > 0;
        if (pending && run?.Id != project.PendingAttemptId) run = null;
        if (run is not null && run.Id != result?.Id && !pending && result?.CreatedUtc > run.StartedUtc) run = null;
        if (result != null && !pending && run == null)
            run = new(result.Id, "ready", result.CreatedUtc, result.GeneratedWith, null,
                result.Model, result.Mode, result.UltraProfile, result.OutputResolution);
        bool inUse = operation != null;
        var status = operation?.Phase switch
        {
            BackgroundOperationPhase.Paused or BackgroundOperationPhase.Waiting => ClipLibraryStatus.Paused,
            BackgroundOperationPhase.Running or BackgroundOperationPhase.Pausing or BackgroundOperationPhase.Countdown
                => ClipLibraryStatus.Running,
            _ when run?.State == "failed" => ClipLibraryStatus.Failed,
            _ when run?.State == "stopped" => ClipLibraryStatus.Stopped,
            _ when pending && run?.State == "paused" && ApplicationBackgroundOperations.Current is null => ClipLibraryStatus.Paused,
            _ when pending || run?.State == "running" => ClipLibraryStatus.Stopped,
            _ when result?.ExportedUtc != null => ClipLibraryStatus.Completed,
            _ when result != null => ClipLibraryStatus.Ready,
            _ => ClipLibraryStatus.Draft
        };
        bool intermediate = project.IntermediateExportId is { Length: > 0 } id &&
            id == (pending ? project.PendingAttemptId : run?.Id);
        return new(project, status, run, pending || run?.Id != result?.Id ? null : result,
            inUse || status == ClipLibraryStatus.Paused, intermediate);
    }
}
