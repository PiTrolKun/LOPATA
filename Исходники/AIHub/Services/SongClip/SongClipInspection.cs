namespace AIHub.Services.SongClip;

// Stored next to (never injected into) H3's input. Keys are the final 1-based shot numbers.
internal sealed record SongClipInspectionNotes(string Story, IReadOnlyDictionary<int, string> Scenes);

internal sealed record SongClipInspection(
    SongClipMontagePlan? Montage = null, SongClipVisualPlan? Visual = null,
    SongClipDirectionStory? Story = null, bool Partial = true)
{
    internal static SongClipInspection Initial(SongClipAttempt attempt) => attempt.ApprovedScript is { } script
        ? new(script.Plan, Partial: script.Plan.Shots.Length != script.Analysis.Slots.Length) : new();
}

// The planner exposes the accepted prefix and the renderer its actual input. No polling
// of working files, rereading prompts, additional model calls or changes to batch sizes.
internal sealed class SongClipInspectionFeed : IDisposable
{
    private static readonly AsyncLocal<SongClipInspectionFeed?> Active = new();
    private readonly SongClipInspectionFeed? _previous;
    private readonly string _id, _project;
    private readonly Action<SongClipInspection> _publish;
    private SongClipInspection _latest;

    internal SongClipInspectionFeed(SongClipAttempt attempt, Action<SongClipInspection> publish)
    {
        _id = attempt.Id;
        _project = attempt.ProjectId;
        _latest = SongClipInspection.Initial(attempt);
        _publish = publish;
        _previous = Active.Value;
        Active.Value = this;
    }

    public void Dispose()
    {
        if (ReferenceEquals(Active.Value, this)) Active.Value = _previous;
    }

    internal static SongClipInspectionFeed? For(SongClipAttempt attempt) =>
        Active.Value is { } feed && feed._id == attempt.Id && feed._project == attempt.ProjectId ? feed : null;

    private void Publish(SongClipInspection value)
    {
        _latest = value;
        _publish(value);
    }

    internal void Story(SongClipDirectionStory story) => Publish(_latest with { Story = story });

    internal void Plan(SongClipMontagePlan plan, bool partial = false) =>
        Publish(_latest with { Montage = plan, Partial = partial });

    internal void Plan(SongClipVisualPlan plan, bool partial = false) =>
        Publish(_latest with { Visual = plan, Partial = partial });

    internal void Prefix(IReadOnlyList<SongClipMontagePlan> batches)
    {
        if (batches.Count > 0) Plan(batches[0] with { Shots = batches.SelectMany(b => b.Shots).ToArray() }, true);
    }

    internal void Prefix(IReadOnlyList<SongClipVisualPlan> batches)
    {
        if (batches.Count > 0) Plan(batches[0] with { Scenes = batches.SelectMany(b => b.Scenes).ToArray() }, true);
    }
}
