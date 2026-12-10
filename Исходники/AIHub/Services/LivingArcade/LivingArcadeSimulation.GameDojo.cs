using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeSimulation
{
    private const double GameDojoFreshSeconds = 1.6;
    private readonly Dictionary<string, ActiveGameDojoOrder> _gameDojoOrders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, GameDojoMemory> _gameDojoMemory = new(StringComparer.Ordinal);
    private sealed record ActiveGameDojoOrder(double StartedAt, int Phase, GameDojoPlan Plan);
    private sealed record GameDojoMemory(double Health, double PlayerX);

    internal int GameDojoQueueSeed => _level.Seed;

    internal IReadOnlyList<GameDojoEnemy> GameDojoVisibleEnemies()
    {
        var visible = _enemies.Where(VisibleToGameDojo).Select(enemy =>
        {
            var behavior = enemy.Definition.Behavior;
            var memory = _gameDojoMemory.GetValueOrDefault(enemy.Id);
            return new GameDojoEnemy(enemy.Id, enemy.X, enemy.Y, enemy.Health,
                enemy.MaximumHealth > 0 ? enemy.MaximumHealth : enemy.Definition.Health * _difficulty,
                enemy.IsBoss, enemy.BossPhase, enemy.Definition.TitleEn, behavior?.Role ?? "",
                behavior?.Goal ?? "", behavior?.WhenThreatened ?? "", behavior?.WhenAllyLeaves ?? "",
                CurrentGameDojoAction(enemy)?.ToString() ?? "",
                memory?.Health, memory?.PlayerX, enemy.Definition.Weapon, Math.Max(0, enemy.FireClock),
                enemy.FireClock < GameDojoPlan.Seconds && (enemy.IsBoss || enemy.Y < .74
                    && enemy.Definition.States.Any(state => state.Id == enemy.State && state.ShotInterval > 0)));
        }).ToArray();
        var identifiers = visible.Select(enemy => enemy.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _gameDojoMemory.Keys.Where(id => !identifiers.Contains(id)).ToArray())
            _gameDojoMemory.Remove(id);
        foreach (var id in _gameDojoOrders.Keys.Where(id => !identifiers.Contains(id)).ToArray())
            _gameDojoOrders.Remove(id);
        return visible;
    }

    internal GameDojoObservation ObserveForGameDojo(GameDojoEnemy selected, IReadOnlyList<GameDojoEnemy> visible)
    {
        _gameDojoMemory[selected.Id] = new(selected.Health, _x);
        var enemy = _enemies.Find(enemy => enemy.Id == selected.Id);
        if (enemy is null || !selected.CanFire)
            return new(_level.Number, _progress, _x, selected.Id, visible, false);
        var volley = enemy.IsBoss ? CurrentBossVolley(enemy)
            : OrdinaryEnemyVolley(enemy, (enemy.Source?.States ?? _enemyStates)[enemy.Definition.Id][enemy.State]);
        var line = InspectEnemyFireLine(enemy, volley);
        return new(_level.Number, _progress, _x, selected.Id, visible, line.Ally is not null,
            MayRiskEnemyVolley(enemy, volley, line), line.Ally?.Id);
    }

    internal bool TryApplyGameDojoOrder(GameDojoObservation observation, GameDojoPlan plan)
    {
        if (_paused || _complete || _defeated || observation.Level != _level.Number
            || _progress - observation.Progress is < 0 or > GameDojoFreshSeconds
            || Math.Abs(_x - observation.PlayerX) > .25
            || !Enum.IsDefined(plan.First) || !Enum.IsDefined(plan.Second)) return false;
        var target = _enemies.FirstOrDefault(enemy => enemy.Id == observation.EnemyId && VisibleToGameDojo(enemy));
        var observed = observation.Visible.FirstOrDefault(enemy => enemy.Id == observation.EnemyId);
        if (target is null || observed is null || observed.Phase != target.BossPhase
            || Distance(target.X, target.Y, observed.X, observed.Y) > .24) return false;
        if ((plan.First == GameDojoAction.Fire || plan.Second == GameDojoAction.Fire)
            && (!observed.CanFire || observation.AllyInFireLine)) return false;
        if ((plan.First == GameDojoAction.RiskFire || plan.Second == GameDojoAction.RiskFire)
            && (!observed.CanFire || !observation.MayRiskAlly)) return false;
        _gameDojoOrders[target.Id] = new(_progress, target.BossPhase, plan);
        return true;
    }

    // The host can clear an order on a pause, frame-mode change, or controller switch.
    internal void ClearGameDojoOrders()
    {
        _gameDojoOrders.Clear();
        _gameDojoMemory.Clear();
    }

    private static bool VisibleToGameDojo(Enemy enemy) => !enemy.Removed && enemy.Y is >= 0 and <= 1;

    private GameDojoAction? CurrentGameDojoAction(Enemy enemy)
    {
        if (!_gameDojoOrders.TryGetValue(enemy.Id, out var order)) return null;
        var elapsed = _progress - order.StartedAt;
        if (elapsed < 0 || elapsed >= GameDojoPlan.Seconds || enemy.BossPhase != order.Phase)
        {
            _gameDojoOrders.Remove(enemy.Id);
            return null;
        }
        return order.Plan.At(elapsed);
    }
}
