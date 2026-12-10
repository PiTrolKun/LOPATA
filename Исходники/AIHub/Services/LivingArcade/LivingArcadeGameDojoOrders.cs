using AIHub.Models;

namespace AIHub.Services.LivingArcade;

internal enum GameDojoAction { Hold, Approach, Retreat, Left, Right, Fire, RiskFire }

internal sealed record GameDojoEnemy(string Id, double X, double Y, double Health, double MaxHealth, bool Boss,
    int Phase, string Title, string Role, string Goal, string WhenThreatened, string WhenAllyLeaves,
    string ActiveOrder, double? HealthAtLastObservation, double? PlayerXAtLastObservation,
    LivingArcadeGeneratedWeapon? Weapon, double ShotCooldown, bool CanFire)
{
    internal double Weight => (Boss ? 8 : 1) + Math.Clamp(MaxHealth / 15, 0, 5);
}

internal sealed record GameDojoObservation(int Level, double Progress, double PlayerX, string EnemyId,
    IReadOnlyList<GameDojoEnemy> Visible, bool AllyInFireLine, bool MayRiskAlly = false, string? BlockingAllyId = null);

internal readonly record struct GameDojoPlan(GameDojoAction First, GameDojoAction Second)
{
    internal const double Seconds = 2;
    internal GameDojoAction At(double seconds) => seconds < Seconds / 2 ? First : Second;
}

/// <summary>Random weighted passes give stronger foes an earlier turn and give every stable visible foe a turn.</summary>
internal sealed class LivingArcadeGameDojoQueue(int seed)
{
    private readonly Random _random = new(seed);
    private readonly Queue<string> _pass = new();

    internal GameDojoEnemy? Next(IReadOnlyList<GameDojoEnemy> visible)
    {
        while (_pass.TryDequeue(out var pending))
            if (visible.FirstOrDefault(enemy => enemy.Id == pending) is { } member)
                return member;
        if (visible.Count == 0) return null;
        var shuffled = visible.OrderBy(enemy => -Math.Log(1 - _random.NextDouble()) / enemy.Weight).ToArray();
        foreach (var enemy in shuffled.Skip(1)) _pass.Enqueue(enemy.Id);
        return shuffled[0];
    }

    internal void Clear() => _pass.Clear();
}
