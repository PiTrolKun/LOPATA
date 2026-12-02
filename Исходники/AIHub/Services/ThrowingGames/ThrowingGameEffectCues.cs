namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameEffectCues
{
    private readonly Cue[] _cues;
    private int _next;
    private int _footsteps;

    internal ThrowingGameEffectCues(ThrowingGameStandTrial trial, double release, bool side, double? flyby = null)
    {
        var cues = new List<Cue> { new(release, side ? ThrowingGameEffect.Cannon : ThrowingGameEffect.Throw) };
        var flight = trial.Flight;
        if (trial.FirstPart is not null)
            cues.Add(new(release + flight.Time, ThrowingGameEffect.ObjectImpact));
        else if (flight.Contact is not null && trial.Hit != ThrowingGameStandHit.Direct)
            cues.Add(new(release + flight.Time, ThrowingGameEffect.TerrainImpact));
        if (flight.Contact is not null && flight.Remaining == 0)
            cues.Add(new(release + flight.Time, ThrowingGameEffect.ShovelBreak, Result: true));
        foreach (var time in trial.PartImpactTimes)
            cues.Add(new(release + time, ThrowingGameEffect.PartCollision));
        if (trial.Hit == ThrowingGameStandHit.Chain && trial.ParticipatingParts >= 2 && trial.TargetHitTime is { } hit)
            cues.Add(new(release + hit, ThrowingGameEffect.Domino, Result: true));
        if (flyby is { } pass) cues.Add(new(release + pass, ThrowingGameEffect.Flyby));
        _cues = cues.OrderBy(cue => cue.Time).ToArray();
    }

    internal void Advance(double time, int footsteps, bool skipped, Action<ThrowingGameEffect> play)
    {
        if (!skipped && footsteps > _footsteps) play(ThrowingGameEffect.Footsteps);
        _footsteps = footsteps;
        while (_next < _cues.Length && _cues[_next].Time <= time + 1e-8)
        {
            var cue = _cues[_next++];
            if (!skipped || cue.Result) play(cue.Effect);
        }
    }

    private readonly record struct Cue(double Time, ThrowingGameEffect Effect, bool Result = false);
}
