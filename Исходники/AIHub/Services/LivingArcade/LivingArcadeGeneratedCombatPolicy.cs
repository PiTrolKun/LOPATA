using System.Globalization;
using System.IO;
using AIHub.Models;

namespace AIHub.Services.LivingArcade;

internal static class LivingArcadeGeneratedCombatPolicy
{
    internal static readonly string[] ManeuverTriggers = ["under_fire", "wounded", "ally_nearby", "player_close"];
    internal static readonly string[] BossManeuverTriggers = ["under_fire", "wounded", "player_close", "phase_start"];
    internal static readonly string[] ManeuverLanes = ["same", "left", "right", "toward_player", "away_player", "away_ally"];
    internal static readonly string[] ManeuverDepths = ["same", "hold", "approach", "retreat"];
    internal const double MinimumManeuverSeconds = .45, MaximumManeuverSeconds = 1.15;
    internal const double MinimumManeuverCooldown = 2.4, MaximumManeuverCooldown = 5.2;

    internal static void Validate(LivingArcadeLevel level)
    {
        foreach (var enemy in level.EnemyTypes)
        {
            Validate(enemy.Behavior);
            ValidateManeuvers(enemy.Maneuvers);
            Validate(enemy.Weapon, hostile: true);
        }
        if (level.GeneratedCombat is not { } combat) return;
        if (combat.PlayerWeapon is null || combat.Bonus is null || combat.Penalty is null
            || combat.Ally is null || combat.ChaoticAlly is null
            || level.EnemyTypes.Any(e => e.Behavior is null || e.Weapon is null))
            throw Invalid("The generated combat pack is incomplete.");
        Validate(combat.PlayerWeapon);
        Validate(combat.Bonus, negative: false);
        Validate(combat.Penalty, negative: true);
        Validate(combat.Ally);
        Validate(combat.ChaoticAlly);
        Validate(combat.BossBehavior);
        ValidateManeuvers(combat.BossManeuvers, boss: true);
        Validate(combat.BossWeapon, hostile: true);
        if (level.Number % 3 == 0 && (combat.BossBehavior is null || combat.BossWeapon is null))
            throw Invalid("A boss stage requires its boss profile and weapon.");
    }

    internal static void ValidateManeuvers(List<LivingArcadeEnemyManeuver>? maneuvers, bool boss = false)
    {
        if (maneuvers is null) return;
        var triggers = boss ? BossManeuverTriggers : ManeuverTriggers;
        if (maneuvers.Count is < 1 or > 2 || maneuvers.Any(maneuver => maneuver is null
                || !triggers.Contains(maneuver.Trigger, StringComparer.Ordinal)
                || !ManeuverLanes.Contains(maneuver.Lane, StringComparer.Ordinal)
                || !ManeuverDepths.Contains(maneuver.Depth, StringComparer.Ordinal)
                || (maneuver.Lane == "same" && maneuver.Depth == "same")
                || maneuver.Lane == "away_ally" && maneuver.Trigger != "ally_nearby"
                || !Range(maneuver.Seconds, MinimumManeuverSeconds, MaximumManeuverSeconds)
                || !Range(maneuver.Cooldown, MinimumManeuverCooldown, MaximumManeuverCooldown))
            || maneuvers.Select(maneuver => maneuver.Trigger).Distinct(StringComparer.Ordinal).Count() != maneuvers.Count)
            throw Invalid("Invent one or two distinct maneuver triggers with a bounded lane or depth change.");
    }

    internal static void Validate(LivingArcadeBehavior? behavior)
    {
        if (behavior is not null && (!Text(behavior.Role, 70) || !Text(behavior.Goal, 160)
            || !Text(behavior.WhenThreatened, 160) || !Text(behavior.WhenAllyLeaves, 160)))
            throw Invalid("An enemy profile needs four bounded descriptions.");
    }

    internal static void Validate(LivingArcadeGeneratedWeapon? weapon, bool hostile = false)
    {
        if (weapon is null) return;
        if (!Text(weapon.NameRu, 72) || !Text(weapon.NameEn, 72)
            || !Range(weapon.Damage, .15, hostile ? 14 : 4)
            || !Range(weapon.ShotSeconds, hostile ? .55 : .13, 3)
            || weapon.Pellets is < 1 or > 3 || !Range(weapon.SpreadDegrees, 0, 70)
            || !Range(weapon.Speed, .15, 1.6) || weapon.Pierces is < 0 or > 2
            || !Range(weapon.BlastRadius, 0, .08) || !Color(weapon.Color)
            || !TryReadSilhouette(weapon.Silhouette, out _)
            || weapon.Voice is not { } voice
            || voice.StartHz is < 90 or > 2200 || voice.EndHz is < 60 or > 2200
            || !Range(voice.Seconds, .045, .34) || !Range(voice.Noise, 0, .8)
            || !hostile && weapon.Damage * weapon.Pellets / weapon.ShotSeconds > 13)
            throw Invalid("Weapon power, timing, projectile shape, or sound is outside its supported bounds.");
    }

    internal static void Validate(LivingArcadeGeneratedAlly ally)
    {
        if (!Text(ally.NameRu, 72) || !Text(ally.NameEn, 72)
            || !Range(ally.Power, 0, 1) || !Color(ally.Color) || ally.Weapon is null)
            throw Invalid("An ally needs a generated name, color, bounded power and weapon.");
        Validate(ally.Weapon);
    }

    private static void Validate(LivingArcadeGeneratedEffect effect, bool negative)
    {
        if (!Text(effect.NameRu, 72) || !Text(effect.NameEn, 72) || !Color(effect.Color)
            || effect.Trigger is not ("always" or "moving" or "still")
            || !Range(effect.Seconds, 2, negative ? 6 : 8) || !Range(effect.DamageScale, .65, 1.75)
            || !Range(effect.FireScale, .65, 1.55) || !Range(effect.MoveScale, .65, 1.35)
            || !Range(effect.HealthChange, -10, 18)
            || (negative
                ? effect.DamageScale >= 1 && effect.FireScale >= 1 && effect.MoveScale >= 1 && effect.HealthChange >= 0
                : effect.DamageScale <= 1 && effect.FireScale <= 1 && effect.MoveScale <= 1 && effect.HealthChange <= 0))
            throw Invalid("An effect needs an actual advantage or penalty and bounded conditions.");
    }

    internal static bool TryReadSilhouette(string? value, out (double X, double Y)[] points) =>
        TryReadOutline(value, 8, out points);

    internal static bool TryReadModelSilhouette(string? value, out (double X, double Y)[] points)
    {
        if (!TryReadOutline(value, 16, out points)) return false;
        if (points.Length <= 8) return true;

        // Keep the model's vertex order and remove the corners that change its outline the least.
        var originalArea = DoubleArea(points);
        var outline = points.ToList();
        while (outline.Count > 8)
        {
            var least = double.PositiveInfinity;
            var remove = 0;
            for (var index = 0; index < outline.Count; index++)
            {
                var previous = outline[(index + outline.Count - 1) % outline.Count];
                var point = outline[index];
                var next = outline[(index + 1) % outline.Count];
                var change = Math.Abs(Cross(previous, point) + Cross(point, next) - Cross(previous, next));
                if (change >= least) continue;
                least = change;
                remove = index;
            }
            outline.RemoveAt(remove);
        }
        var area = DoubleArea(outline);
        if (area / originalArea is < .70 or > 1.30 || Math.Abs(area) < .9) return false;
        points = outline.ToArray();
        return true;
    }

    private static bool TryReadOutline(string? value, int maximumVertices, out (double X, double Y)[] points)
    {
        points = [];
        if (value is null || value.Length is < 8 or > 200) return false;
        var vertices = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (vertices.Length < 3 || vertices.Length > maximumVertices) return false;
        points = new (double X, double Y)[vertices.Length];
        for (var index = 0; index < vertices.Length; index++)
        {
            var pair = vertices[index].Split(',');
            if (pair.Length != 2 || !double.TryParse(pair[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                || !double.TryParse(pair[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                || !Range(x, -2, 2) || !Range(y, -3, 3)) return false;
            points[index] = (x, y);
        }
        return Math.Abs(DoubleArea(points)) >= .9;
    }

    private static double DoubleArea(IReadOnlyList<(double X, double Y)> outline)
    {
        var area = 0d;
        for (var index = 0; index < outline.Count; index++)
            area += Cross(outline[index], outline[(index + 1) % outline.Count]);
        return area;
    }

    private static double Cross((double X, double Y) a, (double X, double Y) b) => a.X * b.Y - b.X * a.Y;

    internal static bool Color(string? color) => color?.Length == 7 && color[0] == '#'
        && color.Skip(1).All(char.IsAsciiHexDigit);
    private static bool Text(string? value, int length) => !string.IsNullOrWhiteSpace(value)
        && value.Length <= length && value.All(c => !char.IsControl(c));
    private static bool Range(double value, double minimum, double maximum) =>
        double.IsFinite(value) && value >= minimum && value <= maximum;
    private static InvalidDataException Invalid(string detail) =>
        new("Arcade.Ai.InvalidOutput") { Data = { ["ValidationDetail"] = detail } };
}
