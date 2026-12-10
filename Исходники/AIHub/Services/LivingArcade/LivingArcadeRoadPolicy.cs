using System.IO;
using AIHub.Models;

namespace AIHub.Services.LivingArcade;

internal static class LivingArcadeRoadPolicy
{
    internal const double PlayerY = .86;
    internal const double PlayerRadius = .025;
    internal const double RoadSpeed = .18;
    internal const double RoadStartY = -.04;
    internal const double CorridorWidth = 6 * PlayerRadius;
    private const double RoadLeft = .04;
    private const double RoadRight = .96;
    // At 1.5x selective road speed, heavy, drag and both generated effects can overlap.
    private const double MinimumLateralTravelPerWorldSecond = .07;
    internal const double EntryCenteringSeconds = (.5 - RoadLeft - PlayerRadius) / MinimumLateralTravelPerWorldSecond;

    internal static void Validate(LivingArcadeLevel level)
    {
        if (level.RoadPieces is not { Count: > 0 } road) return;
        if (road.Count > 48 || road.Any(piece => piece is null
            || !Within(piece.At, 0, level.DurationSeconds)
            || !Within(piece.Width, .03, .45) || !Within(piece.Depth, .02, .2)
            || !Within(piece.X, RoadLeft + piece.Width / 2, RoadRight - piece.Width / 2)
            || !Within(piece.Health, .25, 40) || !Within(piece.Damage, .25, 40)
            || piece.Kind is not ("cover" or "spikes" or "lethal_spikes"))
            || !HasContinuousPassage(road))
            throw new InvalidDataException("LivingArcade.InvalidLevel");
    }

    private static bool Within(double value, double minimum, double maximum) =>
        double.IsFinite(value) && value >= minimum && value <= maximum;

    /// <summary>
    /// Sweep exact road crossing times. Reachable corridor centers are propagated within
    /// each open component and must intersect the next one at every boundary.
    /// </summary>
    internal static bool HasContinuousPassage(IReadOnlyList<LivingArcadeRoadPiece> road)
    {
        var events = road.SelectMany(piece =>
        {
            var halfDepth = piece.Depth / 2 + PlayerRadius;
            var centerTime = piece.At + (PlayerY - RoadStartY) / RoadSpeed;
            return new[] { new RoadEvent(centerTime - halfDepth / RoadSpeed, true, piece),
                new RoadEvent(centerTime + halfDepth / RoadSpeed, false, piece) };
        }).OrderBy(change => change.At).GroupBy(change => change.At);
        var active = new List<LivingArcadeRoadPiece>();
        var corridor = FreeCenters(active);
        var reachable = new List<Interval> { new(.5, .5) };
        var previousTime = 0d;
        foreach (var group in events)
        {
            var travel = Math.Max(0, group.Key - previousTime) * MinimumLateralTravelPerWorldSecond;
            var possible = new List<Interval>();
            foreach (var lane in corridor)
                foreach (var center in reachable)
                    if (Intersection(lane, center) is { } start)
                        possible.Add(new(Math.Max(lane.Left, start.Left - travel), Math.Min(lane.Right, start.Right + travel)));

            // At a common boundary, treat both entering and exiting pieces as active.
            foreach (var change in group.Where(change => change.Arrives)) active.Add(change.Piece);
            reachable = Intersect(possible, FreeCenters(active));
            if (reachable.Count == 0) return false;
            foreach (var change in group.Where(change => !change.Arrives)) active.Remove(change.Piece);
            corridor = FreeCenters(active);
            previousTime = group.Key;
        }
        return true;
    }

    private static List<Interval> FreeCenters(List<LivingArcadeRoadPiece> active)
    {
        var result = new List<Interval>();
        var cursor = RoadLeft;
        foreach (var piece in active.OrderBy(piece => piece.X - piece.Width / 2))
        {
            AddGap(piece.X - piece.Width / 2);
            cursor = Math.Max(cursor, piece.X + piece.Width / 2);
        }
        AddGap(RoadRight);
        return result;

        void AddGap(double end)
        {
            if (end - cursor + 1e-10 >= CorridorWidth)
                result.Add(new(cursor + CorridorWidth / 2, Math.Max(cursor + CorridorWidth / 2, end - CorridorWidth / 2)));
        }
    }

    private static List<Interval> Intersect(List<Interval> left, List<Interval> right)
    {
        var result = new List<Interval>();
        foreach (var a in left)
            foreach (var b in right)
                if (Intersection(a, b) is { } interval) result.Add(interval);
        if (result.Count < 2) return result;
        var ordered = result.OrderBy(interval => interval.Left).ToArray();
        result.Clear();
        var cursor = ordered[0];
        foreach (var next in ordered.Skip(1))
        {
            if (next.Left <= cursor.Right) cursor = new(cursor.Left, Math.Max(cursor.Right, next.Right));
            else { result.Add(cursor); cursor = next; }
        }
        result.Add(cursor);
        return result;
    }

    private static Interval? Intersection(Interval a, Interval b)
    {
        var left = Math.Max(a.Left, b.Left);
        var right = Math.Min(a.Right, b.Right);
        return left <= right ? new(left, right) : null;
    }

    private readonly record struct Interval(double Left, double Right);
    private sealed record RoadEvent(double At, bool Arrives, LivingArcadeRoadPiece Piece);

    internal static double EnterRoadVelocity(double y, ref bool entered, LivingArcadeEnemyState state, double velocity)
    {
        if (state.DepthMotion is null) return velocity;
        entered |= y >= .08;
        return entered ? velocity : Math.Max(RoadSpeed, velocity);
    }

    internal static double EnemyDepthVelocity(LivingArcadeEnemyDefinition enemy, LivingArcadeEnemyState state) =>
        state.DepthMotion switch
        {
            "stationary" => RoadSpeed,
            "hold_distance" => 0,
            "close" => Math.Min(.58, RoadSpeed + enemy.Speed * state.ForwardSpeed),
            "retreat" => Math.Max(-.24, RoadSpeed - enemy.Speed * state.ForwardSpeed),
            _ => state.Motion == "hold" ? 0 : enemy.Speed * state.ForwardSpeed
        };
}
