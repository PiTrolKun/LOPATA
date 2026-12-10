using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeSimulation
{
    private const double HostileShotRadius = .009;
    private double _nextRiskyEnemyVolley;

    private readonly record struct HostileVolley(double X, double Y, double Aim, double Spread, int Count,
        double Damage, double BlastRadius = 0, double FanOffset = 0)
    {
        internal double Angle(int index) => FanOffset == 0 ? HostilePelletAngle(Aim, Spread, Count, index)
            : HostilePelletAngle(Aim + (index < Count / 2 ? -FanOffset : FanOffset), Spread, Count / 2, index % (Count / 2));
    }

    private readonly record struct EnemyFireLine(Enemy? Ally, int OpenHitsOnPlayer, bool EndangersBoss);

    private static double HostilePelletAngle(double aim, double spread, int count, int index) =>
        count == 1 ? aim : aim + ((double)index / (count - 1) - .5) * spread;

    private HostileVolley OrdinaryEnemyVolley(Enemy enemy, LivingArcadeEnemyState state)
    {
        var aim = Math.Atan2(_x - enemy.X, LivingArcadeRoadPolicy.PlayerY - enemy.Y);
        return enemy.Definition.Weapon is { } weapon
            ? new(enemy.X, enemy.Y, aim, weapon.SpreadDegrees * Math.PI / 180, weapon.Pellets,
                weapon.Damage * _difficulty, weapon.BlastRadius)
            : new(enemy.X, enemy.Y, aim, state.ShotSpread * Math.PI / 180, state.ShotCount, 9 * _difficulty);
    }

    private HostileVolley CurrentBossVolley(Enemy boss)
    {
        var y = boss.Y + boss.Definition.Radius * .6;
        var aim = Math.Atan2(_x - boss.X, LivingArcadeRoadPolicy.PlayerY - y);
        if (boss.Definition.Weapon is { } weapon)
            return new(boss.X, y, boss.BossPhase == 3 ? Math.Sin(boss.Age * 1.3) * .35 : aim,
                weapon.SpreadDegrees * Math.PI / 180, weapon.Pellets,
                weapon.Damage * _difficulty * (.85 + boss.BossPhase * .07), weapon.BlastRadius);
        return boss.BossPhase switch
        {
            1 => new(boss.X, y, aim, .22, 3, 9 * _difficulty),
            2 => new(boss.X, y, aim, .12, 4, 9 * _difficulty, FanOffset: .26),
            _ => new(boss.X, y, Math.Sin(boss.Age * 1.3) * .25, 1.25, 7, 9 * _difficulty)
        };
    }

    private EnemyFireLine InspectEnemyFireLine(Enemy shooter, HostileVolley volley)
    {
        Enemy? obstructing = null;
        var closest = double.PositiveInfinity;
        var openHits = 0;
        var bossExposed = false;
        for (var index = 0; index < volley.Count; index++)
        {
            var angle = volley.Angle(index);
            var dx = Math.Sin(angle);
            var dy = Math.Cos(angle);
            var player = ShotRayEntry(volley.X, volley.Y, dx, dy, _x, LivingArcadeRoadPolicy.PlayerY,
                LivingArcadeRoadPolicy.PlayerRadius + HostileShotRadius + volley.BlastRadius);
            var roadEnd = Math.Min(dx > 0 ? (1.1 - volley.X) / dx : dx < 0 ? (-.1 - volley.X) / dx : double.PositiveInfinity,
                dy > 0 ? (LivingArcadeRoadPolicy.PlayerY - volley.Y) / dy : dy < 0 ? -volley.Y / dy : double.PositiveInfinity);
            var limit = Math.Max(0, player ?? roadEnd);
            foreach (var cover in _roadObstacles)
            {
                var piece = cover.Piece;
                if (piece.Kind == "cover" && cover.Health > 0 && CrossesRoadRectangle(volley.X - piece.X, volley.Y - cover.Y,
                    volley.X + dx * limit - piece.X, volley.Y + dy * limit - cover.Y,
                    piece.Width / 2 + HostileShotRadius, piece.Depth / 2 + HostileShotRadius, out var first))
                    limit *= first;
            }
            var blocked = false;
            foreach (var ally in _enemies)
            {
                if (ReferenceEquals(shooter, ally) || ally.Removed || ally.Y < 0) continue;
                var touch = ShotRayEntry(volley.X, volley.Y, dx, dy, ally.X, ally.Y,
                    ally.Definition.Radius + HostileShotRadius);
                if (touch is { } contact && contact <= limit)
                {
                    blocked = true;
                    bossExposed |= ally.IsBoss;
                    if (contact < closest) { closest = contact; obstructing = ally; }
                }
                else if (player is { } playerContact && playerContact <= limit && volley.BlastRadius > 0
                    && Distance(volley.X + dx * playerContact, volley.Y + dy * playerContact, ally.X, ally.Y)
                        <= volley.BlastRadius + ally.Definition.Radius)
                {
                    bossExposed |= ally.IsBoss;
                    if (playerContact < closest) { closest = playerContact; obstructing = ally; }
                }
            }
            if (!blocked && player is { } impact && impact <= limit) openHits++;
        }
        return new(obstructing, openHits, bossExposed);
    }

    private static double? ShotRayEntry(double x, double y, double dx, double dy, double cx, double cy, double radius)
    {
        var offsetX = cx - x;
        var offsetY = cy - y;
        var forward = offsetX * dx + offsetY * dy;
        var perpendicular = offsetX * dy - offsetY * dx;
        var discriminant = radius * radius - perpendicular * perpendicular;
        if (discriminant < 0) return null;
        var chord = Math.Sqrt(discriminant);
        return forward + chord < 0 ? null : Math.Max(0, forward - chord);
    }

    private bool MayRiskEnemyVolley(Enemy shooter, HostileVolley volley, EnemyFireLine line) =>
        line.Ally is not null && !line.EndangersBoss && line.OpenHitsOnPlayer > 0 && _progress >= _nextRiskyEnemyVolley
        && _health <= Math.Min(_hero.MaxHealth * .35, volley.Damage * line.OpenHitsOnPlayer)
        && Distance(volley.X, volley.Y, _x, LivingArcadeRoadPolicy.PlayerY) <= (shooter.IsBoss ? .66 : .43);

    private bool PermitEnemyVolley(Enemy shooter, HostileVolley volley, GameDojoAction? order)
    {
        var line = InspectEnemyFireLine(shooter, volley);
        if (line.Ally is not { } ally) return true;
        if ((order is null or GameDojoAction.RiskFire) && MayRiskEnemyVolley(shooter, volley, line))
        {
            _nextRiskyEnemyVolley = _progress + 12;
            return true;
        }

        // A blocked actor checks again after a short hesitation. It never banks a second volley.
        shooter.FireClock = .18;
        if (!shooter.IsCourier && shooter.Age >= shooter.NextFireSidestepAt)
        {
            var side = shooter.X - ally.X;
            if (Math.Abs(side) < .02 || shooter.X is < .16 or > .84) side = .5 - shooter.X;
            shooter.FireSidestepDirection = side >= 0 ? 1 : -1;
            shooter.FireSidestepUntil = shooter.Age + .46;
            shooter.NextFireSidestepAt = shooter.Age + 1.65;
        }
        return false;
    }
}
