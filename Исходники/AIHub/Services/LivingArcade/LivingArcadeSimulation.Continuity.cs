using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeSimulation
{
    private bool _seamlessLevels;
    private double _nextExtensionWave;
    private Random? _extensionRandom;
    private ExtensionEnemySource[] _extensionSources = [];

    internal bool IsInExtension { get; private set; }
    internal bool CompletionNeedsCommit { get; private set; }

    internal void EnableSeamlessLevels(LivingArcadeLevel[] earlierLevels, double? completedProgress = null)
    {
        _seamlessLevels = true;
        _extensionRandom = new Random(unchecked(_level.Seed * 397 ^ _level.Number * 7919 ^ _attemptNumber));
        // Retain full definitions with their original look, equipment and spawn graph.
        UseEarlierWaveSources(earlierLevels);
        if (completedProgress is not { } resume) return;
        _progress = Math.Max(_level.DurationSeconds, resume);
        _spawnIndex = _schedule.Count;
        _eventIndex = _events.Length;
        _roadIndex = _roadSchedule.Length;
        _bossStarted = true;
        IsInExtension = true;
        _nextExtensionWave = _progress + .8;
    }

    internal void UseEarlierWaveSources(LivingArcadeLevel[] earlierLevels) =>
        _extensionSources = earlierLevels.Prepend(_level).Select(level => new ExtensionEnemySource(level)).ToArray();

    private void ReachStageEnd()
    {
        if (_seamlessLevels)
        {
            IsInExtension = true;
            CompletionNeedsCommit = true;
            _nextExtensionWave = _progress + .8;
        }
        else _complete = true;
        Sound?.Invoke("complete");
    }

    internal void ConfirmStageCommitted() => CompletionNeedsCommit = false;

    private void AddExtensionWave()
    {
        if (CompletionNeedsCommit || _defeated || _paused || _progress < _nextExtensionWave || _enemies.Count >= 12) return;
        _nextExtensionWave = _progress + 6;
        var random = _extensionRandom!;
        var count = Math.Min(3, 12 - _enemies.Count);
        var hasLargeEnemy = _enemies.Any(enemy => enemy.Definition.EncounterClass == "rare-large");
        for (var index = 0; index < count; index++)
        {
            var source = _extensionSources[random.Next(_extensionSources.Length)];
            var enemy = source.Roots[random.Next(source.Roots.Length)];
            var large = enemy.EncounterClass == "rare-large";
            if (large && (index > 0 || hasLargeEnemy)) continue;
            var margin = Math.Max(.12, enemy.Radius);
            SpawnEnemyFromSource(enemy.Id, margin + random.NextDouble() * (1 - 2 * margin), -.03 - index * .018, source);
            if (large) break;
        }
    }

    internal IReadOnlyList<LivingArcadeEnemyDefinition> AllEnemyArtwork()
    {
        // Old wave actors and their future children can outlive a seam.
        var inherited = _enemies.Where(enemy => enemy.Source is not null).Select(enemy => enemy.Source!)
            .Distinct().SelectMany(source => source.Types.Values);
        return EnemyDefinitions.Concat(_extensionSources.SelectMany(source => source.Types.Values))
            .Concat(inherited).Distinct<LivingArcadeEnemyDefinition>(ReferenceEqualityComparer.Instance).ToArray();
    }

    internal void CarryCombatTo(LivingArcadeSimulation next)
    {
        if (!IsInExtension || CompletionNeedsCommit || _defeated || next._level.Number != _level.Number + 1)
            throw new InvalidOperationException("LivingArcade.LevelNotComplete");
        next._x = _x;
        next._angle = _angle;
        next._health = next._level.RestoreHeroHealthOnEntry ? next._hero.MaxHealth
            : Math.Clamp(_health / _hero.MaxHealth * next._hero.MaxHealth, double.Epsilon, next._hero.MaxHealth);
        next._fireClock = _fireClock;
        next._nextRiskyEnemyVolley = next._progress + Math.Max(0, _nextRiskyEnemyVolley - _progress);
        next._upCooldown = _upCooldown;
        next._downCooldown = _downCooldown;
        next._superCooldown = _superCooldown;
        next._hurtGrace = _hurtGrace;
        next._effect = _effect;
        next._effectSeconds = _effectSeconds;
        next._superFlash = _superFlash;
        next._fog = _fog;
        next._powerup = _powerup;
        next._powerupSeconds = _powerupSeconds;
        next._negative = _negative;
        next._negativeSeconds = _negativeSeconds;
        next._recentBonus = _recentBonus;
        next._bonusFeedbackSeconds = _bonusFeedbackSeconds;
        next._previous = _previous;
        next._serial = _serial;
        foreach (var actor in next._helpers)
        {
            var previous = _helpers.Find(helper => helper.State.Id == actor.State.Id);
            if (previous is null) continue;
            actor.X = previous.X;
            actor.Y = previous.Y;
            actor.Age = previous.Age;
            actor.FireClock = previous.FireClock;
            actor.HurtGrace = previous.HurtGrace;
            actor.Random = previous.Random;
        }
        next._enemies.AddRange(_enemies);
        next._shots.AddRange(_shots.Where(shot => !shot.Spent));
        next._pickups.AddRange(_pickups.Where(pickup => !pickup.Collected));
        CarryGeneratedEffectsTo(next);
        TransferRoadTo(next);
    }

    private sealed class ExtensionEnemySource
    {
        internal readonly Dictionary<string, LivingArcadeEnemyDefinition> Types;
        internal readonly Dictionary<string, IReadOnlyDictionary<string, LivingArcadeEnemyState>> States;
        internal readonly LivingArcadeEnemyDefinition[] Roots;
        internal readonly bool CanManeuver;

        internal ExtensionEnemySource(LivingArcadeLevel level)
        {
            CanManeuver = level.Number > 1 && !level.Authored;
            Types = level.EnemyTypes.ToDictionary(enemy => enemy.Id, StringComparer.Ordinal);
            States = level.EnemyTypes.ToDictionary(enemy => enemy.Id,
                enemy => (IReadOnlyDictionary<string, LivingArcadeEnemyState>)enemy.States.ToDictionary(state => state.Id, StringComparer.Ordinal),
                StringComparer.Ordinal);
            Roots = level.Waves.Select(wave => Types[wave.EnemyId]).Distinct().ToArray();
        }
    }
}
