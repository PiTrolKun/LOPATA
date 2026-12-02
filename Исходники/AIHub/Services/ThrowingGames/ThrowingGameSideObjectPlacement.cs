using System.Text.Json.Serialization;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameSideObjectPlacement(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThrowingGameImagePoint? Shovel = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ThrowingGameImagePoint? Enemy = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double ShovelDepth = 0,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double EnemyDepth = 0)
{
    internal bool IsValid => InBounds(Shovel) && InBounds(Enemy)
        && ShovelDepth is >= -1 and <= 1 && EnemyDepth is >= -1 and <= 1;

    internal ThrowingGameSideObjectPlacement? AfterMarkerChanges(ThrowingGameLayout previous, ThrowingGameLayout current)
    {
        if (previous == current) return this;
        var keepShovel = (previous.ShovelX, previous.ShovelY) == (current.ShovelX, current.ShovelY);
        var keepEnemy = (previous.EnemyX, previous.EnemyY) == (current.EnemyX, current.EnemyY);
        var placement = new ThrowingGameSideObjectPlacement(keepShovel ? Shovel : null, keepEnemy ? Enemy : null,
            keepShovel ? ShovelDepth : 0, keepEnemy ? EnemyDepth : 0);
        return placement is { Shovel: null, Enemy: null, ShovelDepth: 0, EnemyDepth: 0 } ? null : placement;
    }

    internal static ThrowingGameImagePoint? InCrop(ThrowingGameLayout layout, double u, double v)
    {
        var x = (u - layout.ViewX) / layout.ViewWidth;
        var y = (v - layout.ViewY) / layout.ViewHeight;
        const double tolerance = 1e-12;
        return x is >= -tolerance and <= 1 + tolerance && y is >= -tolerance and <= 1 + tolerance
            ? new(Math.Clamp(x, 0, 1), Math.Clamp(y, 0, 1))
            : null;
    }

    internal static ThrowingGameImagePoint DropToGround(ThrowingGameImagePoint point, ThrowingGameSideGround? ground)
    {
        if (ground is not { IsValid: true }
            || !(point.X >= Math.Min(ground.X1, ground.X2) && point.X <= Math.Max(ground.X1, ground.X2)))
            return point;
        return point with { Y = Math.Clamp(ground.At(point.X), 0, 1) };
    }

    private static bool InBounds(ThrowingGameImagePoint? point) =>
        point is null or { X: >= 0 and <= 1, Y: >= 0 and <= 1 };
}
