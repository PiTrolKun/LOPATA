using System.IO;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipScreenwriter
{
    private SongClipLyricSource? _lyrics;

    internal SongClipLyricSource Lyrics => _lyrics ??= SongClipVisualProtocol.Source(Attempt);

    internal SongClipMontagePlan CurrentPlan(SongClipScriptVersion version)
    {
        var plan = version.CurrentPlan();
        return version.Timing is { } timing
            ? SongClipMontageProtocol.RefreshTimedAnchors(plan, Lyrics, timing.Current.Slots) : plan;
    }

    internal void ApplyTiming(SongClipScriptVersion version, SongClipTimingChange change)
    {
        var analysis = SelectedAnalysis(version);
        if (!ReferenceEquals(change.Before, version.Slots(analysis))) throw InvalidTiming();
        if (!change.Changed) return;
        var current = version.Timing?.Current ?? version.MergedLayout ?? new(change.Before, []);
        var unreviewed = current.Unreviewed.Union(change.ShiftedScenes).Order().ToArray();
        var next = new SongClipTimingRevision(change.After, unreviewed);
        ValidateTiming(analysis, version, next);
        SaveTiming(version, new(next, [.. (version.Timing?.Previous ?? []), current]));
    }

    internal void UndoTiming(SongClipScriptVersion version)
    {
        var analysis = SelectedAnalysis(version);
        if (version.Timing is not { Previous.Length: > 0 } timing) return;
        var previous = timing.Previous[^1];
        ValidateTiming(analysis, version, previous);
        SaveTiming(version, timing.Previous.Length == 1 ? null : new(previous, timing.Previous[..^1]));
    }

    internal void ReviewTiming(SongClipScriptVersion version, int scene)
    {
        _ = SelectedAnalysis(version);
        var revision = version.Timing?.Current ?? version.MergedLayout;
        if (revision is null || !revision.Unreviewed.Contains(scene)) return;
        var reviewed = revision with { Unreviewed = revision.Unreviewed.Where(index => index != scene).ToArray() };
        if (version.Timing is { } timing)
            SaveTiming(version, timing with { Current = reviewed });
        else
        {
            version.MergedLayout = reviewed;
            try { Save(); }
            catch { version.MergedLayout = revision; throw; }
        }
    }

    private SongClipMontageAnalysis SelectedAnalysis(SongClipScriptVersion version) =>
        State is { } state && state.Selected == version && version.Complete ? state.Analysis : throw InvalidTiming();

    private static void ValidateTiming(SongClipMontageAnalysis original, SongClipScriptVersion version, SongClipTimingRevision revision)
    {
        var count = version.MergedLayout?.Slots?.Length ?? original.Slots.Length;
        if (!version.HasCompletePlan(original) || revision?.Slots is null || revision.Slots.Length != count
            || count > original.Slots.Length || revision.Unreviewed is null
            || revision.Unreviewed.Any(index => index < 1 || index > revision.Slots.Length)
            || revision.Unreviewed.Length != revision.Unreviewed.Distinct().Count()) throw InvalidTiming();
        SongClipSceneTiming.Validate(original with { Slots = revision.Slots });
    }

    private void SaveTiming(SongClipScriptVersion version, SongClipTimingHistory? timing)
    {
        var before = version.Timing;
        version.Timing = timing;
        try { Save(); }
        catch { version.Timing = before; throw; }
    }

    private static InvalidDataException InvalidTiming() => new("SongClip.Screenwriter.TimingInvalid");
}
