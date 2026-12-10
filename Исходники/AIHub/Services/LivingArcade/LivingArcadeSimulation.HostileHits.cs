namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeSimulation
{
    private const double ShotContactRadius = .009;
    private readonly List<HostileContact> _hostileContacts = [];

    private readonly record struct HostileContact(double Time, double Angle = 0, Enemy? Enemy = null,
        Helper? Helper = null, RoadObstacle? Cover = null);

    private readonly record struct ShotImpact(double X, double Y, double Time);

    private void CollideHostileShot(Shot shot, double previousPlayerX)
    {
        _hostileContacts.Clear();
        var cover = FindRoadShotContact(shot, out var coverTime);
        if (cover is not null) _hostileContacts.Add(new(coverTime, Cover: cover));

        if (shot.Owner is not null)
            foreach (var enemy in _enemies)
            {
                if (!HostileShotCanHit(shot, enemy)
                    || !ShotHits(shot, enemy.PreviousX, enemy.PreviousY, enemy.X, enemy.Y,
                        enemy.Definition.Radius + ShotContactRadius, out var angle, out var time)) continue;
                _hostileContacts.Add(new(time, angle, Enemy: enemy));
            }

        foreach (var helper in _helpers)
            if (ShotHits(shot, helper.PreviousX, helper.PreviousY, helper.X, helper.Y, .031, out _, out var time))
                _hostileContacts.Add(new(time, Helper: helper));

        if (FindPlayerShotContact(shot, previousPlayerX, out var playerTime))
            _hostileContacts.Add(new(playerTime));

        if (_hostileContacts.Count > 1)
        {
            if (shot.Pierces > 0) _hostileContacts.Sort(CompareContacts);
            else
            {
                var nearest = _hostileContacts[0];
                for (var index = 1; index < _hostileContacts.Count; index++)
                    if (CompareContacts(_hostileContacts[index], nearest) < 0) nearest = _hostileContacts[index];
                _hostileContacts[0] = nearest;
                _hostileContacts.RemoveRange(1, _hostileContacts.Count - 1);
            }
        }

        foreach (var contact in _hostileContacts)
        {
            var impact = ShotImpactAt(shot, contact.Time);
            if (contact.Enemy is { } enemy)
            {
                if (!HostileShotCanHit(shot, enemy)) continue;
                HitEnemyWithHostileShot(shot, enemy, contact.Angle, impact, previousPlayerX);
                if (!shot.Spent) continue;
            }
            else if (contact.Cover is { } hitCover)
            {
                if (hitCover.Health <= 0) continue;
                HitRoadCover(shot, hitCover, impact);
                ExplodeHostileAt(shot, impact, previousPlayerX, hitCover: hitCover);
            }
            else if (contact.Helper is { } helper)
            {
                if (helper.State.Health <= 0) continue;
                HurtHelper(helper, shot.Damage);
                ExplodeHostileAt(shot, impact, previousPlayerX, hitHelper: helper);
            }
            else
            {
                Hurt(shot.Damage, enemyHit: shot.Owner is not null);
                ExplodeHostileAt(shot, impact, previousPlayerX, hitPlayer: true);
            }
            shot.Spent = true;
            break;
        }
    }

    private static bool HostileShotCanHit(Shot shot, Enemy enemy) =>
        !enemy.Removed && !ReferenceEquals(shot.Owner, enemy) && !shot.HitEnemies.Contains(enemy);

    private static int CompareContacts(HostileContact left, HostileContact right)
    {
        var time = left.Time.CompareTo(right.Time);
        return time != 0 ? time : (right.Cover is not null).CompareTo(left.Cover is not null);
    }

    private bool FindPlayerShotContact(Shot shot, double previousPlayerX, out double time)
    {
        const double playerY = LivingArcadeRoadPolicy.PlayerY;
        const double radius = LivingArcadeRoadPolicy.PlayerRadius + ShotContactRadius;
        // Enemy rockets retain their existing proximity trigger. Cover can still shield the player.
        if (shot.SplashRadius > 0
            && ShotHits(shot, previousPlayerX, playerY, _x, playerY, radius + shot.SplashRadius, out _, out time)
            && BlastPathIsOpen(ShotImpactAt(shot, time), Interpolate(previousPlayerX, _x, time), playerY, null))
            return true;
        return ShotHits(shot, previousPlayerX, playerY, _x, playerY, radius, out _, out time);
    }

    private void HitEnemyWithHostileShot(Shot shot, Enemy enemy, double angle, ShotImpact impact, double previousPlayerX)
    {
        shot.HitEnemies.Add(enemy);
        enemy.Flash = .08;
        if (LivingArcadeKillability.BlocksHit(enemy.ShieldMode, enemy.WeakSpotAngle, enemy.WeakSpotWidth, angle))
        {
            shot.Spent = true;
            return;
        }
        enemy.Health -= shot.Damage;
        ExplodeHostileAt(shot, impact, previousPlayerX);
        if (enemy.Health <= 0) Kill(enemy, creditPlayer: false);
        if (shot.Pierces <= 0) shot.Spent = true;
        else
        {
            shot.Pierces--;
            shot.Damage *= .8;
        }
    }

    private void ExplodeHostileAt(Shot shot, ShotImpact impact, double previousPlayerX, RoadObstacle? hitCover = null,
        Helper? hitHelper = null, bool hitPlayer = false)
    {
        if (shot.SplashRadius <= 0) return;
        CreateExplosion(impact.X, impact.Y, shot.SplashRadius, .75);
        var blast = shot.Damage * .65;
        bool InBlast(double x, double y, double radius) =>
            Distance(x, y, impact.X, impact.Y) <= shot.SplashRadius + radius && BlastPathIsOpen(impact, x, y, hitCover);

        if (!hitPlayer && InBlast(Interpolate(previousPlayerX, _x, impact.Time),
            LivingArcadeRoadPolicy.PlayerY, LivingArcadeRoadPolicy.PlayerRadius))
            Hurt(blast, enemyHit: shot.Owner is not null);
        foreach (var helper in _helpers.ToArray())
            if (!ReferenceEquals(hitHelper, helper) && InBlast(Interpolate(helper.PreviousX, helper.X, impact.Time),
                Interpolate(helper.PreviousY, helper.Y, impact.Time), .022))
                HurtHelper(helper, blast);

        if (shot.Owner is null) return;
        var victims = _enemies.Where(enemy => HostileShotCanHit(shot, enemy))
            .Select(enemy => (Enemy: enemy, X: Interpolate(enemy.PreviousX, enemy.X, impact.Time),
                Y: Interpolate(enemy.PreviousY, enemy.Y, impact.Time)))
            .Where(victim => InBlast(victim.X, victim.Y, victim.Enemy.Definition.Radius))
            .OrderBy(victim => Distance(victim.X, victim.Y, impact.X, impact.Y)).Take(3).ToArray();
        foreach (var (enemy, x, y) in victims)
        {
            shot.HitEnemies.Add(enemy);
            enemy.Flash = .12;
            var angle = Math.Atan2(impact.X - x, y - impact.Y) * 180 / Math.PI;
            if (LivingArcadeKillability.BlocksHit(enemy.ShieldMode, enemy.WeakSpotAngle, enemy.WeakSpotWidth, angle)) continue;
            enemy.Health -= blast;
            if (enemy.Health <= 0) Kill(enemy, creditPlayer: false);
        }
    }

    private bool BlastPathIsOpen(ShotImpact impact, double x, double y, RoadObstacle? hitCover)
    {
        foreach (var cover in _roadObstacles)
        {
            if (cover.Piece.Kind != "cover" || cover.Health <= 0 && !ReferenceEquals(cover, hitCover)) continue;
            var centerY = Interpolate(cover.PreviousY, cover.Y, impact.Time);
            if (CrossesRoadRectangle(impact.X - cover.Piece.X, impact.Y - centerY, x - cover.Piece.X, y - centerY,
                cover.Piece.Width / 2, cover.Piece.Depth / 2, out _)) return false;
        }
        return true;
    }

    private static ShotImpact ShotImpactAt(Shot shot, double time) =>
        new(Interpolate(shot.PreviousX, shot.X, time), Interpolate(shot.PreviousY, shot.Y, time), time);

    private static bool ShotHits(Shot shot, double oldX, double oldY, double x, double y, double radius,
        out double angle, out double time)
    {
        if (OutsideAxis(shot.PreviousX - oldX, shot.X - x, radius)
            || OutsideAxis(shot.PreviousY - oldY, shot.Y - y, radius))
        {
            angle = time = 0;
            return false;
        }
        return LivingArcadeKillability.SweptHit(shot.PreviousX, shot.PreviousY, shot.X, shot.Y,
            oldX, oldY, x, y, radius, out angle, out time);
    }

    private static bool OutsideAxis(double before, double after, double radius) =>
        before < -radius && after < -radius || before > radius && after > radius;

    private static double Interpolate(double start, double end, double time) => start + (end - start) * time;
}
