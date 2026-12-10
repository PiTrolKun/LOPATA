using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeSimulation
{
    internal const double ExplosionLifetime = .46;
    private readonly List<RoadObstacle> _roadObstacles = [];
    private readonly List<CourierBomb> _courierBombs = [];
    private readonly List<LivingArcadeExplosionView> _explosions = [];
    private LivingArcadeRoadPiece[] _roadSchedule = [];
    private int _roadIndex, _explosionId;
    private double _roadSpawnDelay;
    private bool _courierSpawned;
    private Enemy? _activeCourier, _leftEscort, _rightEscort;

    private bool HasPendingRoad => _roadIndex < _roadSchedule.Length;

    private void PrepareRoad(LivingArcadeLevel level) =>
        _roadSchedule = level.RoadPieces?.OrderBy(piece => piece.At).ToArray() ?? [];

    private void TransferRoadTo(LivingArcadeSimulation next)
    {
        next._roadObstacles.AddRange(_roadObstacles);
        next._courierBombs.AddRange(_courierBombs);
        next._explosions.AddRange(_explosions);
        next._explosionId = _explosionId;
        // After the old corridor clears, leave time to reach the new layout's validated entry lane.
        var roadClearance = 0d;
        foreach (var obstacle in _roadObstacles)
        {
            var trailingEdge = LivingArcadeRoadPolicy.PlayerY + LivingArcadeRoadPolicy.PlayerRadius + obstacle.Piece.Depth / 2;
            if (obstacle.Y < trailingEdge)
                roadClearance = Math.Max(roadClearance, (trailingEdge - obstacle.Y) / LivingArcadeRoadPolicy.RoadSpeed);
        }
        next._roadSpawnDelay = roadClearance + LivingArcadeRoadPolicy.EntryCenteringSeconds;
    }

    private void AdvanceRoad(double worldSeconds, double realSeconds, double previousPlayerX)
    {
        for (var index = _explosions.Count - 1; index >= 0; index--)
        {
            var explosion = _explosions[index];
            var age = explosion.Age + realSeconds;
            if (age >= ExplosionLifetime) _explosions.RemoveAt(index);
            else _explosions[index] = explosion with { Age = age };
        }

        foreach (var obstacle in _roadObstacles)
        {
            obstacle.PreviousY = obstacle.Y;
            obstacle.Y += LivingArcadeRoadPolicy.RoadSpeed * worldSeconds;
        }

        while (HasPendingRoad && _roadSchedule[_roadIndex].At + _roadSpawnDelay <= _progress)
        {
            var ordinal = _roadIndex++;
            var piece = _roadSchedule[ordinal];
            var y = LivingArcadeRoadPolicy.RoadStartY
                + (_progress - piece.At - _roadSpawnDelay) * LivingArcadeRoadPolicy.RoadSpeed;
            var styleOffset = (int)(unchecked((uint)_level.Seed * 0x9E3779B9u) >> 30);
            var previousOfKind = _roadSchedule.Take(ordinal).Count(previous => previous.Kind == piece.Kind);
            _roadObstacles.Add(new(piece, y, (styleOffset + previousOfKind) % 3));
        }

        foreach (var obstacle in _roadObstacles)
        {
            if (_defeated || obstacle.HeroContact || obstacle.Piece.Kind == "cover") continue;
            var radius = LivingArcadeRoadPolicy.PlayerRadius;
            if (!CrossesRoadRectangle(previousPlayerX - obstacle.Piece.X,
                    LivingArcadeRoadPolicy.PlayerY - obstacle.PreviousY, _x - obstacle.Piece.X,
                    LivingArcadeRoadPolicy.PlayerY - obstacle.Y, obstacle.Piece.Width / 2 + radius,
                    obstacle.Piece.Depth / 2 + radius, out _)) continue;
            obstacle.HeroContact = true;
            if (obstacle.Piece.Kind == "lethal_spikes")
            {
                _damage += _health;
                _health = 0;
                _defeated = true;
                Sound?.Invoke("defeat");
            }
            else Hurt(obstacle.Piece.Damage);
        }

        _roadObstacles.RemoveAll(obstacle => obstacle.Y - obstacle.Piece.Depth / 2 > 1.12 || obstacle.Health <= 0);
        AdvanceCourierBombs(worldSeconds);
    }

    private static void AdvanceEnemyDepth(Enemy enemy, LivingArcadeEnemyState state, GameDojoAction? action,
        (double X, double Y)? escort, ActiveEnemyManeuver? maneuver, double seconds)
    {
        if (enemy.IsCourier && enemy.Y >= .22) enemy.CourierDeparting = true;
        var velocity = enemy.IsCourier
            ? enemy.CourierDeparting ? -.053 : LivingArcadeRoadPolicy.RoadSpeed
            : LivingArcadeRoadPolicy.EnemyDepthVelocity(enemy.Definition, state);
        if (action is null && escort is { } assignment)
            velocity = Math.Clamp((assignment.Y - enemy.Y) * 2, -.09, .27);
        velocity = action switch
        {
            GameDojoAction.Approach => enemy.Y >= .67 ? 0 : .30,
            GameDojoAction.Retreat => -.13,
            GameDojoAction.Left or GameDojoAction.Right => LivingArcadeRoadPolicy.RoadSpeed,
            GameDojoAction.Hold => 0,
            _ => EnemyManeuverDepth(enemy, maneuver, velocity, seconds)
        };
        if (!enemy.IsCourier)
            velocity = LivingArcadeRoadPolicy.EnterRoadVelocity(enemy.Y, ref enemy.EnteredRoad, state, velocity);
        enemy.Y += velocity * seconds;
    }

    private void UpdateCourierEscort()
    {
        _activeCourier = _enemies.Find(enemy => enemy.IsCourier && enemy.Y is >= .015 and <= .32);
        _leftEscort = _rightEscort = null;
        if (_activeCourier is not { } courier) return;
        var firstDistance = .45;
        var secondDistance = .45;
        foreach (var enemy in _enemies)
        {
            if (enemy.IsCourier || enemy.IsBoss || enemy.Y > .48 || !ReferenceEquals(enemy.Source, courier.Source)) continue;
            var distance = Distance(enemy.X, enemy.Y, courier.X, courier.Y);
            if (distance < firstDistance)
            {
                _rightEscort = _leftEscort;
                secondDistance = firstDistance;
                _leftEscort = enemy;
                firstDistance = distance;
            }
            else if (distance < secondDistance)
            {
                _rightEscort = enemy;
                secondDistance = distance;
            }
        }
        // Keep the formation assignment stable when the two candidates exchange rank.
        if (_leftEscort is not null && _rightEscort is not null
            && string.CompareOrdinal(_leftEscort.Id, _rightEscort.Id) > 0)
            (_leftEscort, _rightEscort) = (_rightEscort, _leftEscort);
    }

    private (double X, double Y)? EscortPosition(Enemy enemy)
    {
        if (_activeCourier is not { } courier) return null;
        var side = ReferenceEquals(enemy, _leftEscort) ? -1 : ReferenceEquals(enemy, _rightEscort) ? 1 : 0;
        if (side == 0) return null;
        var intercept = courier.X + Math.Clamp(_x - courier.X, -.18, .18);
        return (Math.Clamp(intercept + side * .075, .10, .90), courier.Y + .14);
    }

    private bool InterceptRoadShot(Shot shot)
    {
        var cover = FindRoadShotContact(shot, out var time);
        if (cover is null) return false;
        var impact = ShotImpactAt(shot, time);
        HitRoadCover(shot, cover, impact);
        return true;
    }

    private RoadObstacle? FindRoadShotContact(Shot shot, out double earliest)
    {
        RoadObstacle? hit = null;
        earliest = double.PositiveInfinity;
        foreach (var obstacle in _roadObstacles)
        {
            var piece = obstacle.Piece;
            if (piece.Kind != "cover" || obstacle.Health <= 0
                || !CrossesRoadRectangle(shot.PreviousX - piece.X, shot.PreviousY - obstacle.PreviousY,
                    shot.X - piece.X, shot.Y - obstacle.Y, piece.Width / 2 + .009, piece.Depth / 2 + .009, out var time)
                || time >= earliest) continue;
            hit = obstacle;
            earliest = time;
        }
        return hit;
    }

    private void HitRoadCover(Shot shot, RoadObstacle cover, ShotImpact impact)
    {
        shot.Spent = true;
        cover.Health -= shot.Damage;
        if (shot.SplashRadius > 0 && !shot.Hostile)
            CreateExplosion(impact.X, impact.Y, shot.SplashRadius, .75);
        else if (shot.SplashRadius <= 0 && cover.Health <= 0)
            CreateExplosion(cover.Piece.X, cover.Y, Math.Clamp(cover.Piece.Width * .45, .045, .13), .38);
    }

    private static bool CrossesRoadRectangle(double startX, double startY, double endX, double endY,
        double halfWidth, double halfDepth, out double first)
    {
        first = 0;
        var last = 1d;
        return ClipAxis(startX, endX, halfWidth, ref first, ref last)
            && ClipAxis(startY, endY, halfDepth, ref first, ref last);
    }

    private static bool ClipAxis(double start, double end, double extent, ref double first, ref double last)
    {
        var change = end - start;
        if (Math.Abs(change) < 1e-10) return Math.Abs(start) <= extent;
        var a = (-extent - start) / change;
        var b = (extent - start) / change;
        first = Math.Max(first, Math.Min(a, b));
        last = Math.Min(last, Math.Max(a, b));
        return first <= last;
    }

    private void MarkCourier(Enemy enemy)
    {
        if (_courierSpawned || !enemy.Definition.Courier) return;
        _courierSpawned = true;
        enemy.IsCourier = true;
        enemy.CourierSeed = unchecked((uint)_level.Seed ^ ((uint)_level.Number * 0x9E3779B9u));
    }

    private void DropCourierCargo(Enemy enemy)
    {
        if (!enemy.IsCourier) return;
        var trigger = CourierBombMode(enemy.CourierSeed);
        switch (trigger)
        {
            case CourierTrigger.Impact:
                DetonateCourierBomb(enemy.X, enemy.Y);
                break;
            case CourierTrigger.Timer:
            case CourierTrigger.Contact:
                _courierBombs.Add(new(enemy.X, enemy.Y, trigger));
                break;
            default:
                var count = _pickups.Count;
                SpawnPickup(new() { X = enemy.X });
                if (_pickups.Count > count) _pickups[^1].Y = enemy.Y;
                break;
        }
    }

    internal static CourierTrigger CourierBombMode(uint seed)
    {
        var mixed = unchecked((seed ^ (seed >> 16)) * 0x7FEB352Du);
        mixed = unchecked((mixed ^ (mixed >> 15)) * 0x846CA68Bu);
        mixed ^= mixed >> 16;
        // A quarter of couriers carry hazards. The three modes have comparable weights.
        return (mixed % 12) switch
        {
            0 => CourierTrigger.Impact,
            1 => CourierTrigger.Timer,
            2 => CourierTrigger.Contact,
            _ => CourierTrigger.Bonus
        };
    }

    private void AdvanceCourierBombs(double worldSeconds)
    {
        for (var index = _courierBombs.Count - 1; index >= 0; index--)
        {
            var bomb = _courierBombs[index];
            bomb.Y += LivingArcadeRoadPolicy.RoadSpeed * worldSeconds;
            bomb.Age += worldSeconds;
            if (bomb.Trigger == CourierTrigger.Timer && bomb.Age >= CourierBomb.TimerSeconds
                || bomb.Trigger == CourierTrigger.Contact && Distance(bomb.X, bomb.Y, _x, LivingArcadeRoadPolicy.PlayerY) < .05)
            {
                DetonateCourierBomb(bomb.X, bomb.Y);
                _courierBombs.RemoveAt(index);
            }
            else if (bomb.Y > 1.1) _courierBombs.RemoveAt(index);
        }
    }

    private void DetonateCourierBomb(double x, double y)
    {
        const double radius = .14;
        CreateExplosion(x, y, radius, .95);
        var distance = Distance(x, y, _x, LivingArcadeRoadPolicy.PlayerY);
        if (distance <= radius + LivingArcadeRoadPolicy.PlayerRadius)
            Hurt(24 * Math.Clamp(1 - distance / .24, .45, 1), enemyHit: true);
    }

    private void CreateExplosion(double x, double y, double radius, double intensity)
    {
        if (_explosions.Count >= 12) _explosions.RemoveAt(0);
        _explosions.Add(new(++_explosionId, x, y, Math.Clamp(radius, .025, .24), Math.Clamp(intensity, 0, 1), 0));
        var distance = Distance(x, y, _x, LivingArcadeRoadPolicy.PlayerY);
        Sound?.Invoke(distance < .30 ? "explosion_near" : distance < .65 ? "explosion_mid" : "explosion_far");
    }

    private sealed class RoadObstacle(LivingArcadeRoadPiece piece, double y, int variant)
    {
        public readonly LivingArcadeRoadPiece Piece = piece;
        public readonly int Variant = variant;
        public double Y = y, PreviousY = y, Health = piece.Health;
        public bool HeroContact;
    }

    internal enum CourierTrigger { Bonus, Impact, Timer, Contact }

    private sealed class CourierBomb(double x, double y, CourierTrigger trigger)
    {
        public const double TimerSeconds = 1.05;
        public readonly double X = x;
        public double Y = y, Age;
        public readonly CourierTrigger Trigger = trigger;
    }
}
