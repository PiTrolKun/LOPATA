using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeSimulation
{
    private readonly List<Helper> _helpers = [];

    private void InitializeHelpers()
    {
        _hero.Companions = _hero.Companions.Where(c => c.Health > 0).Select(c => c with { }).ToList();
        foreach (var state in _hero.Companions)
            _helpers.Add(NewHelper(state, .35 + _helpers.Count * .3));
    }

    private bool SummonHelper(string kind = "drone", LivingArcadeGeneratedAlly? generated = null)
    {
        if (_helpers.Count >= 2) return false;
        if (kind is not ("drone" or "gunner" or "chaotic")) throw new ArgumentOutOfRangeException(nameof(kind));
        string id;
        do { id = $"helper-{_level.Number}-{_attemptNumber}-{++_serial}"; }
        while (_hero.Companions.Any(c => c.Id == id));
        var power = kind == "chaotic" ? .5 : generated?.Power ?? .5;
        var health = generated is null ? 24 : power >= .95 ? .10
            : Math.Round(8 + (1 - power) * (1 - power) * Math.Max(_hero.MaxHealth, 100) * 1.28, 2);
        var damage = generated is null ? (double?)null : power >= .95 ? 35 : .20 + power * power * 4;
        var state = new LivingArcadeCompanion { Id = id, Kind = kind, Health = health, MaxHealth = health,
            CombatDamage = damage, Weapon = generated?.Weapon, GeneratedColor = generated?.Color };
        _hero.Companions.Add(state);
        _helpers.Add(NewHelper(state, .25));
        Sound?.Invoke(kind == "chaotic" ? "chaotic_laugh" : "bonus");
        return true;
    }

    private void UpdateHelpers(double seconds)
    {
        for (var index = 0; index < _helpers.Count; index++)
        {
            var helper = _helpers[index];
            helper.PreviousX = helper.X;
            helper.PreviousY = helper.Y;
            helper.Age += seconds;
            helper.HurtGrace = Math.Max(0, helper.HurtGrace - seconds);
            var chaotic = helper.State.Kind == "chaotic";
            var targetX = chaotic ? .5 + Math.Sin(helper.Age * 2.4 + index) * .43
                : Math.Clamp(_x + (index % 2 == 0 ? -.085 : .085), .035, .965);
            var targetY = chaotic ? .48 + Math.Sin(helper.Age * 1.43) * .39 : .79;
            var travel = (chaotic ? .62 : .35) * seconds;
            helper.X += Math.Clamp(targetX - helper.X, -travel, travel);
            helper.Y += Math.Clamp(targetY - helper.Y, -.56 * seconds, .56 * seconds);
            helper.FireClock -= seconds;
            if (helper.FireClock > 0) continue;
            var weapon = helper.State.Weapon;
            helper.FireClock += chaotic ? .17 + helper.Random.NextDouble() * .86 : Math.Clamp(weapon?.ShotSeconds ?? (1d / 1.5), .55, 3);
            if (_shots.Count >= 512) continue;
            var angle = chaotic ? helper.Random.NextDouble() * Math.Tau : 0;
            var y = helper.Y - .025;
            var speed = weapon?.Speed ?? .76;
            var pellets = weapon?.Pellets ?? 1;
            var spread = (weapon?.SpreadDegrees ?? 0) * Math.PI / (180 * Math.Max(1, pellets - 1));
            for (var pellet = 0; pellet < pellets && _shots.Count < 512; pellet++)
            {
                var heading = angle + (pellet - (pellets - 1) / 2d) * spread;
                _shots.Add(new()
                {
                    X = helper.X, Y = y, PreviousX = helper.X, PreviousY = y,
                    Vx = Math.Sin(heading) * speed, Vy = -Math.Cos(heading) * speed, Speed = speed,
                    Damage = (helper.State.CombatDamage ?? .7) / pellets, Kind = "helper_shot", OriginX = helper.X, OriginY = y,
                    GeneratedWeapon = weapon, CanHitPlayer = chaotic,
                    Pierces = weapon?.Pierces ?? 0, SplashRadius = weapon?.BlastRadius ?? 0
                });
            }
            if (weapon is not null) RaiseProjectileSound(weapon, "shoot");
        }
    }

    private bool CollideHelpersWithEnemy(Enemy enemy)
    {
        foreach (var helper in _helpers)
        {
            if (Distance(enemy.X, enemy.Y, helper.X, helper.Y) >= enemy.Definition.Radius + .022) continue;
            if (!enemy.IsBoss) { enemy.Removed = true; _enemies.Remove(enemy); }
            HurtHelper(helper, 14 * _difficulty);
            return !enemy.IsBoss;
        }
        return false;
    }

    private void HurtHelper(Helper helper, double damage)
    {
        if (helper.HurtGrace > 0) return;
        helper.State.Health = Math.Max(0, helper.State.Health - damage);
        helper.HurtGrace = .25;
        Sound?.Invoke("hit");
        if (helper.State.Health > 0) return;
        // No resurrection on the next stage or on a repair pickup: only a new rare pickup can summon again.
        _helpers.Remove(helper);
        _hero.Companions.Remove(helper.State);
        Sound?.Invoke("enemy_down");
    }

    private IReadOnlyList<LivingArcadeEntityView> CompanionViews => _helpers.Select(helper =>
        new LivingArcadeEntityView("helper_" + helper.State.Kind + "_" + helper.State.Id,
            helper.X, helper.Y, .022, helper.State.GeneratedColor ?? (helper.State.Kind == "gunner" ? "#F0C674" : "#6FE7E0"), "diamond",
            Math.Clamp(helper.State.Health / helper.State.MaxHealth, 0, 1), Hostile: false,
            Flash: helper.HurtGrace, Age: helper.Age)
        { Health = helper.State.Health, MaxHealth = helper.State.MaxHealth }).ToArray();

    private Helper NewHelper(LivingArcadeCompanion state, double initialFireClock)
    {
        var seed = state.Id.Aggregate(_level.Seed, (hash, ch) => unchecked(hash * 31 + ch));
        return new() { State = state, X = _x, Y = .79, PreviousX = _x, PreviousY = .79,
            FireClock = initialFireClock, Random = new Random(seed) };
    }

    private sealed class Helper
    {
        public LivingArcadeCompanion State = new();
        public required Random Random;
        public double X, Y, PreviousX, PreviousY, Age, FireClock, HurtGrace;
    }
}
