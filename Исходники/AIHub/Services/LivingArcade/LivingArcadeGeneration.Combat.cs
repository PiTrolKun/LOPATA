using System.Globalization;
using System.IO;
using System.Text.Json;
using AIHub.Models;

namespace AIHub.Services.LivingArcade;

public sealed partial class LivingArcadeGeneration
{
    private sealed record VoiceDesign(int Tone, int Tail, int Length, int Noise);
    private sealed record WeaponDesign(string NameRu, string NameEn, int Power, int Interval, int Pellets,
        int Spread, int Speed, int Pierces, int Blast, string Color, string Silhouette, VoiceDesign Voice);
    private sealed record EffectDesign(string NameRu, string NameEn, string Trigger, int Length,
        int Damage, int Cadence, int Movement, int Health, string Color);
    private sealed record AllyDesign(string NameRu, string NameEn, int Power, WeaponDesign Weapon, string Color);
    private sealed record ManeuverDesign(string Trigger, string Lane, string Depth, int Length, int Cooldown);
    private sealed record CombatDesign(WeaponDesign PlayerWeapon, EffectDesign Bonus, EffectDesign Penalty,
        AllyDesign Ally, AllyDesign ChaoticAlly, LivingArcadeBehavior? BossBehavior, WeaponDesign? BossWeapon,
        ManeuverDesign[]? BossManeuvers);
    private sealed record GeneratedEnemy(string Id, LivingArcadeBehavior Behavior,
        WeaponDesign Weapon, string Depth, ManeuverDesign[]? Maneuvers);
    private sealed record RoadDesign(int At, string Lane, int Width, int Depth, string Kind, int Health, int Damage);
    private sealed record CombatPatch(CombatDesign Combat, GeneratedEnemy[] Enemies, RoadDesign[] Road, string CourierSource);

    private Task<LivingArcadeLevel> PrepareCombatAsync(LivingArcadeModelPaths paths, LivingArcadeLevel level,
        LivingArcadeHeroState hero, CancellationToken token)
    {
        const string prompt = """
            Invent distinct arcade weapons and behavior for the given game level. Respond with the specified JSON object.
            Match every listed enemy id exactly once and give each enemy a different role and goal. Use short concrete English phrases for the visual game agent, not single motion words.
            A leader can break formation to attack. A support enemy can cover an ally's retreat. Use the actual behavior and roles in the input to invent a distinct tactic for each enemy.
            Invent one or two reactive maneuvers for each enemy. Each combines a distinct trigger, lateral lane instruction, depth change, length, and cooldown. 'same' preserves that axis; use depth 'hold' to actively hold distance.
            Triggers: under_fire (a nearby incoming shot in its lane), wounded (low health), ally_nearby (a nearby enemy), player_close (the player is close). Use 'away_ally' only on ally_nearby.
            Make the first maneuver of each enemy type visibly distinct. Its trigger and movement combination should express its own role. A leader may close on an opening; a protector may change lanes by its ally; a fragile foe may withdraw when hurt. Invent your own combinations and use different priorities across types instead of repeating one reaction pair. Length and cooldown are 0–100 sliders.
            Every numeric field is an integer from 0 to 100 unless specified otherwise. They are sliders, never literal seconds or coordinates.
            Higher power hits harder, higher interval makes longer pauses, and higher speed moves faster. Pellets are 1 to 3; pierces 0 to 2.
            Spread is the width of a volley. Blast 0 means no explosion. For voice, tone and tail control starting and ending pitch; noise adds grit.
            Silhouette is 3-8 space-separated x,y coordinates of a filled projectile shape using integers or decimal points, x in -2..2 and y in -3..3, facing up. Example: 0,-3 1,0 1,2 -1,2 -1,0.
            Invent a different weapon name, silhouette and voice for the player, each enemy, the ordinary ally and the chaotic ally. Never copy a weapon between roles.
            Bonus and penalty can each affect damage, cadence, movement and health. A 0 means no change. Give at least one stat a positive slider value.
            The engine adds benefits for a bonus and penalties for a penalty. Choose always, moving, or still as a trigger.
            Ally power is a trade-off: 0 is hardy and weak, 100 fragile and very powerful. The chaotic ally is in the middle.
            Create 1 to 4 road objects using lane left or right. At is 0 for early, 100 for late. The engine provides time and room to pass.
            If courier is requested, choose a source enemy ID or empty string. The engine creates one courier. Otherwise set courierSource empty.
            Generate bossBehavior, bossWeapon and one or two bossManeuvers for a boss level. Bosses can use phase_start after the phase warning. Set boss fields to null otherwise. Give every player-facing name in Russian and English.
            """;
        var withBoss = level.Number % 3 == 0;
        var hasCourier = level.Number >= 2 && level.EnemyTypes.Count < 12 && level.Waves.Count < 120
            && level.Waves.Sum(wave => wave.Count) < 400 && new Random(level.Seed ^ 0x3B72ECF9).Next(4) == 0;
        return AskAsync(paths, false, prompt, JsonSerializer.Serialize(new
        {
            level.Number, level.Seed, level.DurationSeconds, level.TitleEn, withBoss, hasCourier,
            enemies = level.EnemyTypes.Select(enemy => new { enemy.Id, enemy.TitleEn, enemy.EncounterClass,
                motion = enemy.States.Select(state => state.Motion).Distinct() }).ToArray(),
        }, LivingArcadeLevelPolicy.JsonOptions), 6400, json =>
        {
            var candidate = ApplyGeneratedCombat(level, json, hasCourier);
            var probe = ProbeBaselineCandidate(candidate, hero, token);
            if (!probe.Accepted)
                throw InvalidCombat("The playable combat pack exceeds the simulation budget. Reduce enemy pellets and firing rate.");
            return candidate;
        }, token,
            responseFormat: CombatResponseFormat(level, withBoss, hasCourier));
    }

    private static LivingArcadeLevel ApplyGeneratedCombat(LivingArcadeLevel level, string json, bool allowCourier)
    {
        if (json.Length is 0 or > 40_000) throw InvalidCombat();
        using var document = JsonDocument.Parse(json);
        LivingArcadeLevelPolicy.RejectDuplicateProperties(document.RootElement);
        var patch = JsonSerializer.Deserialize<CombatPatch>(json, LivingArcadeLevelPolicy.JsonOptions)
            ?? throw InvalidCombat();
        if (patch.Combat is null || patch.Enemies is null || patch.Road is null || patch.CourierSource is null
            || patch.Enemies.Length != level.EnemyTypes.Count || patch.Road.Length is < 1 or > 4
            || patch.Enemies.Any(enemy => enemy is null || enemy.Behavior is null || enemy.Weapon is null || enemy.Maneuvers is null
                || enemy.Depth is not ("stationary" or "hold_distance" or "close" or "retreat"))
            || !patch.Enemies.Select(enemy => enemy.Id).Order(StringComparer.Ordinal)
                .SequenceEqual(level.EnemyTypes.Select(enemy => enemy.Id).Order(StringComparer.Ordinal))
            || patch.CourierSource.Length > 0 && (!allowCourier || level.EnemyTypes.All(enemy => enemy.Id != patch.CourierSource))
            || level.Number % 3 != 0 && (patch.Combat.BossBehavior is not null || patch.Combat.BossWeapon is not null
                || patch.Combat.BossManeuvers is not null)
            || level.Number % 3 == 0 && patch.Combat.BossManeuvers is null)
            throw InvalidCombat();
        var design = patch.Combat;
        var pictures = new HashSet<(string Silhouette, string Color)>();
        var voices = new HashSet<LivingArcadeShotVoice>();
        LivingArcadeGeneratedWeapon Distinct(WeaponDesign? designWeapon, bool hostile = false)
        {
            var weapon = Weapon(designWeapon, hostile);
            if (!LivingArcadeGeneratedCombatPolicy.TryReadModelSilhouette(weapon.Silhouette, out var outline)
                || !LivingArcadeGeneratedCombatPolicy.Color(weapon.Color))
                throw InvalidCombat("Use a hex color and 3 to 8 x,y silhouette vertices that enclose an area.");
            var canonical = Outline(outline);
            var color = weapon.Color.ToUpperInvariant();
            // Preserve the model's art and sound, with procedural variants for identical appearances or voices.
            for (var variant = 1; !pictures.Add((canonical, color)); variant++)
            {
                var reshaped = Outline(outline.Select(point =>
                    (Math.Clamp(point.X * .92 + point.Y * .035 * variant, -2, 2), point.Y)));
                if (LivingArcadeGeneratedCombatPolicy.TryReadSilhouette(reshaped, out _)) canonical = reshaped;
                var blend = 1 - .78 / variant;
                var tint = int.Parse(weapon.Color.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                int Lift(int shift) => (int)Math.Round(((tint >> shift) & 255) * (1 - blend) + 145 * blend);
                color = $"#{Lift(16):X2}{Lift(8):X2}{(Lift(0) + variant * 23) % 256:X2}";
            }
            var voice = weapon.Voice;
            for (var variant = 1; !voices.Add(voice); variant++)
                voice = weapon.Voice with { EndHz = 65 + (weapon.Voice.EndHz - 65 + variant * 137) % 1800 };
            return weapon with { Silhouette = canonical, Color = color, Voice = voice };
        }
        LivingArcadeGeneratedAlly BuildAlly(AllyDesign? ally, bool chaotic = false) => ally is null
            ? throw InvalidCombat("Give both allies a name, power and a weapon.")
            : new(ally.NameRu, ally.NameEn, chaotic ? .5 : Slider(ally.Power, 0, 1), Distinct(ally.Weapon), ally.Color);
        var combat = new LivingArcadeGeneratedCombat(Distinct(design.PlayerWeapon), Effect(design.Bonus, false),
            Effect(design.Penalty, true), BuildAlly(design.Ally), BuildAlly(design.ChaoticAlly, chaotic: true), design.BossBehavior,
            design.BossWeapon is { } bossWeapon ? Distinct(bossWeapon, hostile: true) : null)
        { BossManeuvers = BuildManeuvers(design.BossManeuvers, boss: true) };
        var byId = patch.Enemies.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var enemies = level.EnemyTypes.Select(enemy =>
        {
            var generated = byId[enemy.Id];
            return enemy with
            {
                Behavior = generated.Behavior, Weapon = Distinct(generated.Weapon, hostile: true),
                Maneuvers = BuildManeuvers(generated.Maneuvers),
                States = enemy.States.Select(state => state with
                {
                    DepthMotion = state.Motion is "dash" or "hold" ? null : generated.Depth
                }).ToList()
            };
        }).ToList();
        var waves = level.Waves.ToList();
        if (patch.CourierSource.Length > 0)
        {
            var source = enemies.Single(enemy => enemy.Id == patch.CourierSource);
            var escort = waves.OrderBy(wave => Math.Abs(wave.At - level.DurationSeconds * .65)).First();
            var position = Math.Clamp(escort.X + (escort.X < .5 ? .13 : -.13), .22, .78);
            var courier = source with
            {
                Id = "generated_courier", Courier = true, Maneuvers = null,
                EncounterClass = "normal", Radius = Math.Min(.062, source.Radius), Speed = Math.Max(.15, source.Speed),
                DeathSpawnCount = 0, DeathSpawnId = null, Health = Math.Min(8, source.Health),
                Behavior = source.Behavior! with { Goal = "Carry the marked cargo and escape. Nearby escorts cover your retreat." }
            };
            enemies.Add(courier);
            waves.Add(new() { At = escort.At, X = position, Count = 1, EnemyId = courier.Id });
        }
        var result = level with
        {
            EnemyTypes = enemies, Waves = waves, RoadPieces = ArrangeRoad(patch.Road, level.DurationSeconds), GeneratedCombat = combat
        };
        LivingArcadeLevelPolicy.Validate(result);
        var baseEstimate = LivingArcadeLevelPolicy.EstimateCost(result);
        if (baseEstimate.ExpandedSpawnCount > 1200 || baseEstimate.PeakScheduledEnemies > 80
            || baseEstimate.EstimatedPeakHostileShots > 480)
            throw InvalidCombat(string.Create(CultureInfo.InvariantCulture,
                $"Estimated peak {baseEstimate.EstimatedPeakHostileShots:F0} hostile shots/s. Limit is 480. Reduce enemy pellets to one and increase enemy shotSeconds; omit the courier if crowded."));
        return result;
    }

    private static List<LivingArcadeEnemyManeuver>? BuildManeuvers(ManeuverDesign[]? plans, bool boss = false)
    {
        if (plans is null) return null;
        if (plans.Any(plan => plan is null)) throw InvalidCombat("Maneuvers must be objects.");
        var result = plans.Select(plan => new LivingArcadeEnemyManeuver(plan.Trigger, plan.Lane,
            plan.Lane == "same" && plan.Depth == "same" ? "hold" : plan.Depth,
            Slider(plan.Length, LivingArcadeGeneratedCombatPolicy.MinimumManeuverSeconds, LivingArcadeGeneratedCombatPolicy.MaximumManeuverSeconds),
            Slider(plan.Cooldown, LivingArcadeGeneratedCombatPolicy.MinimumManeuverCooldown, LivingArcadeGeneratedCombatPolicy.MaximumManeuverCooldown))).ToList();
        LivingArcadeGeneratedCombatPolicy.ValidateManeuvers(result, boss);
        return result;
    }

    private static double Slider(int percent, double min, double max)
    {
        if (percent is < 0 or > 100) throw InvalidCombat("A slider must be an integer between 0 and 100.");
        return min + (max - min) * percent / 100;
    }

    private static string Outline(IEnumerable<(double X, double Y)> points) => string.Join(' ',
        points.Select(point => string.Create(CultureInfo.InvariantCulture, $"{point.X:0.######},{point.Y:0.######}")));

    private static LivingArcadeGeneratedWeapon Weapon(WeaponDesign? design, bool hostile = false)
    {
        if (design?.Voice is not { } voice || design.Pellets is < 1 or > 3 || design.Pierces is < 0 or > 2)
            throw InvalidCombat("Give the weapon a voice, 1 to 3 pellets and 0 to 2 pierces.");
        var cycle = hostile ? Slider(design.Interval, .62, 2.6) : Slider(design.Interval, .18, .64);
        var power = hostile ? Slider(design.Power, 1.4, 8)
            : Math.Clamp(Slider(design.Power, Math.Max(3.2, 1.6 * design.Pellets), 12.8) * cycle / design.Pellets, .55, 4);
        return new(design.NameRu, design.NameEn, power, cycle, design.Pellets, Slider(design.Spread, 0, 62),
            Slider(design.Speed, .55, 1.55), design.Pierces, Slider(design.Blast, 0, .068), design.Color,
            design.Silhouette, new((int)Slider(voice.Tone, 130, 1700), (int)Slider(voice.Tail, 65, 1550),
                Slider(voice.Length, .045, .34), Slider(voice.Noise, 0, .8)));
    }

    private static LivingArcadeGeneratedEffect Effect(EffectDesign? design, bool negative)
    {
        if (design is null || design.Damage == 0 && design.Cadence == 0 && design.Movement == 0 && design.Health == 0)
            throw InvalidCombat("Use a nonzero slider for at least one effect property.");
        return new(design.NameRu, design.NameEn, design.Trigger, Slider(design.Length, 2, negative ? 6 : 8),
            Slider(design.Damage, 1, negative ? .65 : 1.75), Slider(design.Cadence, 1, negative ? .65 : 1.55),
            Slider(design.Movement, 1, negative ? .65 : 1.35), Slider(design.Health, 0, negative ? -10 : 18), design.Color);
    }

    private static List<LivingArcadeRoadPiece> ArrangeRoad(RoadDesign[] designs, double duration)
    {
        if (designs.Any(design => design is null || design.Lane is not ("left" or "right")))
            throw InvalidCombat("Give each road object lane left or right.");
        var minimum = 5d;
        var maximum = duration - 6;
        var spacing = Math.Min(8, (maximum - minimum) / designs.Length);
        var road = new List<LivingArcadeRoadPiece>(designs.Length);
        foreach (var design in designs.OrderBy(design => design.At))
        {
            var earliest = road.Count == 0 ? minimum : road[^1].At + spacing;
            var latest = maximum - spacing * (designs.Length - 1 - road.Count);
            var at = Math.Clamp(Slider(design.At, minimum, maximum), Math.Min(earliest, latest), latest);
            road.Add(new() { At = at, X = design.Lane == "left" ? .20 : .80, Kind = design.Kind,
                Width = Slider(design.Width, .07, .27), Depth = Slider(design.Depth, .025, .09),
                Health = Slider(design.Health, 1, 20), Damage = Slider(design.Damage, 1, 20) });
        }
        return road;
    }

    private static LivingArcadeLevel DesignedLayout(LivingArcadeLevel level) => level.GeneratedCombat is null
        ? level : level with
        {
            EnemyTypes = level.EnemyTypes.Where(enemy => !enemy.Courier).ToList(),
            Waves = level.Waves.Where(wave => wave.EnemyId != "generated_courier").ToList()
        };

    private static InvalidDataException InvalidCombat(string detail = "The combat pack must cover known enemies and include a valid uninterrupted route.") => new("Arcade.Ai.InvalidOutput")
    {
        Data = { ["ValidationDetail"] = detail }
    };

    private static object CombatResponseFormat(LivingArcadeLevel level, bool withBoss, bool hasCourier)
    {
        var enemyIds = level.EnemyTypes.Select(enemy => enemy.Id).ToArray();
        object Obj(Dictionary<string, object> properties) => new
            { type = "object", properties, required = properties.Keys.ToArray(), additionalProperties = false };
        object Str(int max = 72) => new { type = "string", maxLength = max };
        object Enum(params string[] values) => new { type = "string", @enum = values };
        object Int(int min, int max) => new { type = "integer", minimum = min, maximum = max };
        object Range() => Int(0, 100);
        object Arr(object items, int min, int max) => new { type = "array", items, minItems = min, maxItems = max };
        object Tint() => new { type = "string", pattern = "^#[0-9A-Fa-f]{6}$" };
        object Behavior() => Obj(new()
        {
            ["role"] = Str(70), ["goal"] = Str(160), ["whenThreatened"] = Str(160), ["whenAllyLeaves"] = Str(160)
        });
        object WeaponFields() => Obj(new()
        {
            ["nameRu"] = Str(), ["nameEn"] = Str(), ["power"] = Range(), ["interval"] = Range(), ["pellets"] = Int(1, 3),
            ["spread"] = Range(), ["speed"] = Range(), ["pierces"] = Int(0, 2),
            ["blast"] = Range(), ["color"] = Tint(), ["silhouette"] = Str(200),
            ["voice"] = Obj(new() { ["tone"] = Range(), ["tail"] = Range(), ["length"] = Range(), ["noise"] = Range() })
        });
        object EffectFields() => Obj(new()
        {
            ["nameRu"] = Str(), ["nameEn"] = Str(), ["trigger"] = Enum("always", "moving", "still"),
            ["length"] = Range(), ["damage"] = Range(), ["cadence"] = Range(), ["movement"] = Range(),
            ["health"] = Range(), ["color"] = Tint()
        });
        object AllyFields() => Obj(new()
        {
            ["nameRu"] = Str(), ["nameEn"] = Str(), ["power"] = Range(), ["weapon"] = WeaponFields(), ["color"] = Tint()
        });
        object Maneuvers(bool boss) => Arr(Obj(new()
        {
            ["trigger"] = Enum(boss ? LivingArcadeGeneratedCombatPolicy.BossManeuverTriggers : LivingArcadeGeneratedCombatPolicy.ManeuverTriggers),
            ["lane"] = Enum(boss ? LivingArcadeGeneratedCombatPolicy.ManeuverLanes[..^1] : LivingArcadeGeneratedCombatPolicy.ManeuverLanes),
            ["depth"] = Enum(LivingArcadeGeneratedCombatPolicy.ManeuverDepths), ["length"] = Range(), ["cooldown"] = Range()
        }), 1, 2);
        object Nothing() => new { type = "null" };
        var pack = Obj(new()
        {
            ["playerWeapon"] = WeaponFields(), ["bonus"] = EffectFields(), ["penalty"] = EffectFields(),
            ["ally"] = AllyFields(), ["chaoticAlly"] = AllyFields(), ["bossBehavior"] = withBoss ? Behavior() : Nothing(),
            ["bossWeapon"] = withBoss ? WeaponFields() : Nothing(), ["bossManeuvers"] = withBoss ? Maneuvers(true) : Nothing()
        });
        var schema = Obj(new()
        {
            ["combat"] = pack,
            ["enemies"] = Arr(Obj(new() { ["id"] = Enum(enemyIds), ["behavior"] = Behavior(), ["weapon"] = WeaponFields(),
                ["depth"] = Enum("stationary", "hold_distance", "close", "retreat"), ["maneuvers"] = Maneuvers(false) }), enemyIds.Length, enemyIds.Length),
            ["road"] = Arr(Obj(new()
            {
                ["at"] = Range(), ["lane"] = Enum("left", "right"), ["width"] = Range(),
                ["depth"] = Range(), ["kind"] = Enum("cover", "spikes", "lethal_spikes"),
                ["health"] = Range(), ["damage"] = Range()
            }), 1, 4),
            ["courierSource"] = Enum(hasCourier ? ["", .. enemyIds] : [""])
        });
        return new { type = "json_schema", json_schema = new { name = "arcade_combat_pack", strict = true, schema } };
    }
}
