using System.Text.Json.Serialization;

namespace AIHub.Models;

public sealed record LivingArcadeBehavior(string Role, string Goal, string WhenThreatened, string WhenAllyLeaves);

public sealed record LivingArcadeEnemyManeuver(string Trigger, string Lane, string Depth, double Seconds, double Cooldown);

public sealed record LivingArcadeShotVoice(int StartHz, int EndHz, double Seconds, double Noise);

public sealed record LivingArcadeGeneratedWeapon(string NameRu, string NameEn, double Damage, double ShotSeconds,
    int Pellets, double SpreadDegrees, double Speed, int Pierces, double BlastRadius, string Color,
    string Silhouette, LivingArcadeShotVoice Voice);

public sealed record LivingArcadeGeneratedEffect(string NameRu, string NameEn, string Trigger, double Seconds,
    double DamageScale, double FireScale, double MoveScale, double HealthChange, string Color);

public sealed record LivingArcadeGeneratedAlly(string NameRu, string NameEn, double Power,
    LivingArcadeGeneratedWeapon Weapon, string Color);

public sealed record LivingArcadeGeneratedCombat(LivingArcadeGeneratedWeapon PlayerWeapon,
    LivingArcadeGeneratedEffect Bonus, LivingArcadeGeneratedEffect Penalty, LivingArcadeGeneratedAlly Ally,
    LivingArcadeGeneratedAlly ChaoticAlly, LivingArcadeBehavior? BossBehavior = null,
    LivingArcadeGeneratedWeapon? BossWeapon = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LivingArcadeEnemyManeuver>? BossManeuvers { get; init; }
}

public sealed partial record LivingArcadeLevel
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LivingArcadeGeneratedCombat? GeneratedCombat { get; set; }
}

public sealed partial record LivingArcadeEnemyDefinition
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LivingArcadeBehavior? Behavior { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LivingArcadeEnemyManeuver>? Maneuvers { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LivingArcadeGeneratedWeapon? Weapon { get; set; }
}

public sealed partial record LivingArcadeHeroState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LivingArcadeGeneratedWeapon? GeneratedWeapon { get; set; }
}

public sealed partial record LivingArcadeCompanion
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public LivingArcadeGeneratedWeapon? Weapon { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? GeneratedColor { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? CombatDamage { get; set; }
}

public sealed partial record LivingArcadeSnapshot
{
    public LivingArcadeGeneratedWeapon? GeneratedWeapon { get; init; }
    public LivingArcadeGeneratedEffect? GeneratedBuff { get; init; }
    public LivingArcadeGeneratedEffect? GeneratedDebuff { get; init; }
}

public sealed partial record LivingArcadeEntityView
{
    public LivingArcadeGeneratedWeapon? Projectile { get; init; }
}
