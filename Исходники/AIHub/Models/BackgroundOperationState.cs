using System.Text.Json;
using Lopata.Inspector;

namespace AIHub.Models;

public enum BackgroundOperationPhase { Running, Pausing, Paused, Waiting, Countdown, Completed, Failed, Canceled }

/// <summary>A durable logical operation, independent of the page and backend process.</summary>
public sealed record BackgroundOperationState
{
    public int Schema { get; init; } = 1;
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public string? Project { get; init; }
    public JsonElement Input { get; init; }
    public JsonElement? Checkpoint { get; init; }
    public BackgroundOperationPhase Phase { get; init; } = BackgroundOperationPhase.Running;
    public bool UserPaused { get; init; }
    // STOP first persists a non-resumable intent. Only confirmed retirement hides the job.
    public bool ManualStopRequested { get; init; }
    public bool ManuallyStopped { get; init; }
    public bool RequiresDecision { get; init; }
    public bool NeedsAttention { get; init; }
    // A private scenario persists only its active checkpoint, never a completed run record.
    public bool Private { get; init; }
    public BackgroundOperationNotice? Notice { get; init; }
    public IReadOnlyList<BackgroundOperationNotice> Notices { get; init; } = [];
    public double ElapsedSeconds { get; init; }
    public MediaGenerationHistory? GenerationHistory { get; init; }
    public string? Detail { get; init; }
    public bool VideoCrashRetryUsed { get; init; }
    public SongClipRepeat[]? ClipRepeats { get; init; }
    public int InspectorAttempts { get; init; }
    public InspectorEvent? LastInspectorFailure { get; init; }
    public string? InspectorPreflightWarning { get; init; }
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;
}

public sealed record BackgroundOperationNotice(string Id, string Kind, string Title, string? Project, bool Private = false);

public sealed record MediaGenerationHistory(DateTimeOffset? StartedUtc, string? ProjectName, string[] OutputPaths);

public sealed class BackgroundOperationWaitingException(string reason) : Exception(reason);

// No user text or paths. The owning operation supplies the durable job identity.
public sealed record SongClipRepeat(string Stage, int Scene, int Total, int Tile, int Tiles,
    string Reason, string Status, bool Offload = false, int? Saved = null, string? Worker = null)
{
    // Only a confirmed first-pass SOL retry needs a matching grid and host workspace.
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? FirstSolTokens { get; init; }
}
