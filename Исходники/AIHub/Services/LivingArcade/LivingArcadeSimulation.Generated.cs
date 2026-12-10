#nullable enable

using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeSimulation
{
    private sealed record GeneratedEffect(LivingArcadeGeneratedEffect Effect, double Remaining);
    private GeneratedEffect? _activeGeneratedBuff, _activeGeneratedDebuff;
    private double _lastLateralMovement;
    public event Action<LivingArcadeShotVoice>? WeaponSound;

    private LivingArcadeGeneratedWeapon? ActiveGeneratedWeapon => CurrentWeaponSeconds == 0 ? _hero.GeneratedWeapon : null;
    private static bool GeneratedEffectApplies(LivingArcadeGeneratedEffect effect, double movement) => effect.Trigger switch
    {
        "moving" => movement > 0,
        "still" => movement == 0,
        _ => true
    };
    private double GeneratedModifier(Func<LivingArcadeGeneratedEffect, double> selector)
    {
        var buff = _activeGeneratedBuff?.Effect;
        var debuff = _activeGeneratedDebuff?.Effect;
        var bonus = buff is not null && GeneratedEffectApplies(buff, _lastLateralMovement) ? selector(buff) : 1;
        var penalty = debuff is not null && GeneratedEffectApplies(debuff, _lastLateralMovement) ? selector(debuff) : 1;
        return bonus * penalty;
    }

    private void AdvanceGeneratedEffects(double seconds)
    {
        if (_activeGeneratedBuff is { } buff)
            _activeGeneratedBuff = buff.Remaining > seconds ? buff with { Remaining = buff.Remaining - seconds } : null;
        if (_activeGeneratedDebuff is { } debuff)
            _activeGeneratedDebuff = debuff.Remaining > seconds ? debuff with { Remaining = debuff.Remaining - seconds } : null;
    }

    private void CarryGeneratedEffectsTo(LivingArcadeSimulation next)
    {
        next._activeGeneratedBuff = _activeGeneratedBuff;
        next._activeGeneratedDebuff = _activeGeneratedDebuff;
        next._lastLateralMovement = _lastLateralMovement;
    }

    private void PrepareGeneratedPickup(Pickup pickup, LivingArcadeMiniEvent definition, int ordinal)
    {
        var pack = _level.GeneratedCombat;
        if (definition.Tutorial || pack is null || definition.BonusKind == "repair"
            || pickup.Kind is "helper" or "chaotic_helper") return;
        if (!pickup.Negative && (ordinal + 1) % 4 == 2)
        {
            pickup.Weapon = pack.PlayerWeapon; pickup.Kind = "generated_weapon";
            return;
        }
        pickup.GeneratedEffect = pickup.Negative ? pack.Penalty : pack.Bonus;
        pickup.Kind = "generated_effect";
    }

    private double CollectGeneratedEffect(LivingArcadeGeneratedEffect effect, bool negative)
    {
        var previous = negative ? _activeGeneratedDebuff : _activeGeneratedBuff;
        // A new pickup can replace an effect, with the original expiry as its upper bound.
        var duration = Math.Min(previous?.Remaining ?? effect.Seconds, effect.Seconds);
        var active = new GeneratedEffect(effect, duration);
        if (negative) _activeGeneratedDebuff = active;
        else _activeGeneratedBuff = active;
        if (!GeneratedEffectApplies(effect, _lastLateralMovement)) return duration;
        if (effect.HealthChange < 0) Hurt(-effect.HealthChange);
        else _health = Math.Min(_hero.MaxHealth, _health + effect.HealthChange);
        return duration;
    }

    private void RaiseProjectileSound(LivingArcadeGeneratedWeapon? weapon, string fallback)
    {
        if (weapon is not null) WeaponSound?.Invoke(weapon.Voice);
        else Sound?.Invoke(fallback);
    }

    private bool TryShootGeneratedEnemy(Enemy enemy, double aim, double scale = 1, double returnAfter = 0)
    {
        if (enemy.Definition.Weapon is not { } weapon) return false;
        RaiseProjectileSound(weapon, "shoot");
        var origin = enemy.Y + (enemy.IsBoss ? enemy.Definition.Radius * .6 : 0);
        for (var index = 0; index < weapon.Pellets; index++)
        {
            if (_shots.Count >= 512) break;
            var angle = HostilePelletAngle(aim, weapon.SpreadDegrees * Math.PI / 180, weapon.Pellets, index);
            _shots.Add(new()
            {
                X = enemy.X, Y = origin, PreviousX = enemy.X, PreviousY = origin,
                OriginX = enemy.X, OriginY = origin, Owner = enemy,
                Vx = Math.Sin(angle) * weapon.Speed, Vy = Math.Cos(angle) * weapon.Speed,
                Hostile = true, Kind = "generated", Damage = weapon.Damage * _difficulty * scale,
                Speed = weapon.Speed, GeneratedWeapon = weapon, SplashRadius = weapon.BlastRadius, ReturnAfter = returnAfter,
                Pierces = weapon.Pierces
            });
        }
        return true;
    }

}
