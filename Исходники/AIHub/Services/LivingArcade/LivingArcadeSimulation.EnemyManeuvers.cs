using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeSimulation
{
    private static readonly LivingArcadeEnemyManeuver[] DefaultEnemyManeuvers =
    [
        new("wounded", "same", "retreat", .68, 4.5),
        new("under_fire", "away_player", "same", .62, 4.2)
    ];

    private sealed record ActiveEnemyManeuver(double EndAge, double? LateralSpeed, string Depth);

    private ActiveEnemyManeuver? GetEnemyManeuver(Enemy enemy, bool interrupted)
    {
        if (!enemy.CanManeuver || enemy.IsCourier || enemy.Definition.Behavior is null) return null;
        if (interrupted)
        {
            enemy.Maneuver = null;
            return null;
        }
        if (enemy.Maneuver is { } active && enemy.Age < active.EndAge) return active;
        enemy.Maneuver = null;
        if (enemy.Age < enemy.NextManeuverAt || enemy.Y is < .11 or > .68) return null;
        enemy.NextManeuverAt = enemy.Age + .24;
        IReadOnlyList<LivingArcadeEnemyManeuver> plans = enemy.Definition.Maneuvers is { } predefined
            ? predefined : DefaultEnemyManeuvers;
        foreach (var plan in plans)
        {
            var neighbor = plan.Trigger == "ally_nearby" ? NearbyManeuverAlly(enemy) : null;
            var triggered = plan.Trigger switch
            {
                "under_fire" => HasIncomingShot(enemy),
                "wounded" => enemy.Health <= enemy.MaximumHealth * .42,
                "ally_nearby" => neighbor is not null,
                "player_close" => LivingArcadeRoadPolicy.PlayerY - enemy.Y <= (enemy.IsBoss ? .55 : .32)
                    && Math.Abs(_x - enemy.X) <= .21,
                "phase_start" => enemy.StateTime is >= 1 and < 2.35,
                _ => false
            };
            if (!triggered) continue;
            var openSide = enemy.X < .5 ? 1 : -1;
            var lateral = plan.Lane switch
            {
                "left" => -1,
                "right" => 1,
                "toward_player" => Math.Sign(_x - enemy.X),
                "away_player" => Math.Abs(_x - enemy.X) < .024 ? openSide : Math.Sign(enemy.X - _x),
                "away_ally" when neighbor is not null => Math.Abs(enemy.X - neighbor.X) < .024
                    ? openSide : Math.Sign(enemy.X - neighbor.X),
                _ => 0
            };
            var lateralLimit = enemy.IsBoss ? .13 : Math.Max(.045, enemy.Definition.Radius);
            if (plan.Depth == "same" && (lateral == 0 || lateral < 0 && enemy.X <= lateralLimit + .02
                || lateral > 0 && enemy.X >= 1 - lateralLimit - .02)) continue;
            var endAge = enemy.Age + plan.Seconds;
            enemy.NextManeuverAt = endAge + plan.Cooldown;
            enemy.Maneuver = new(endAge, plan.Lane == "same" ? null : (enemy.IsBoss ? .19 : .25) * lateral, plan.Depth);
            return enemy.Maneuver;
        }
        return null;
    }

    private Enemy? NearbyManeuverAlly(Enemy actor)
    {
        Enemy? nearest = null;
        var best = .20;
        foreach (var ally in _enemies)
        {
            if (ReferenceEquals(ally, actor) || ally.Removed || ally.Y < 0) continue;
            var distance = Math.Abs(ally.X - actor.X) + Math.Abs(ally.Y - actor.Y);
            if (distance >= best) continue;
            nearest = ally;
            best = distance;
        }
        return nearest;
    }

    private bool HasIncomingShot(Enemy enemy)
    {
        foreach (var shot in _shots)
        {
            if (shot.Hostile || shot.Spent || shot.Vy >= 0) continue;
            var until = (enemy.Y - shot.Y) / shot.Vy;
            if (until is >= .10 and <= .48 && Math.Abs(shot.X + shot.Vx * until - enemy.X) < enemy.Definition.Radius + .025)
                return true;
        }
        return false;
    }

    private static double EnemyManeuverDepth(Enemy enemy, ActiveEnemyManeuver? maneuver, double plannedSpeed, double seconds)
    {
        var near = enemy.IsBoss ? .44 : .67;
        var far = enemy.IsBoss ? .14 : .09;
        return maneuver?.Depth switch
        {
            "hold" => 0,
            "approach" => Math.Min(enemy.IsBoss ? .12 : .30, Math.Max(0, near - enemy.Y) / seconds),
            "retreat" => -Math.Min(enemy.IsBoss ? .12 : .15, Math.Max(0, enemy.Y - far) / seconds),
            _ => plannedSpeed
        };
    }
}
