namespace AIHub.Services.ThrowingGames;

internal readonly record struct ThrowingGameZonePoint(double X, double Z)
{
    internal bool IsValid => X is >= 0 and <= 1 && Z is >= 0 and <= 1;
}

internal enum ThrowingGameZonePurpose { ShovelMovement, EnemyMovement, EnemySpawn }

internal enum ThrowingGameZoneShape { Rectangle, Square, Circle, Polygon }

internal sealed partial record ThrowingGameObjectZone(
    ThrowingGameZonePurpose Purpose, ThrowingGameZoneShape Shape, ThrowingGameZonePoint[] Vertices)
{
    internal const int MaximumVertices = 128;
    private const int CircleVertices = 48;

    internal bool IsValid => Enum.IsDefined(Purpose) && Vertices is { Length: >= 3 and <= MaximumVertices }
        && (Shape switch
        {
            ThrowingGameZoneShape.Rectangle or ThrowingGameZoneShape.Square => Vertices.Length == 4,
            ThrowingGameZoneShape.Circle => Vertices.Length == CircleVertices,
            ThrowingGameZoneShape.Polygon => true,
            _ => false
        })
        && ValidContour(Vertices);
}

internal sealed record ThrowingGameObjectZones(ThrowingGameObjectZone[] Zones)
{
    internal static ThrowingGameObjectZones Empty { get; } = new([]);

    internal bool IsValid => Zones is { Length: <= 3 }
        && Zones.All(zone => zone is { IsValid: true })
        && Zones.Select(zone => zone.Purpose).Distinct().Count() == Zones.Length;

    internal bool IsComplete => IsValid
        && Zones.Any(zone => zone.Purpose == ThrowingGameZonePurpose.ShovelMovement)
        && Zones.Any(zone => zone.Purpose == ThrowingGameZonePurpose.EnemyMovement);

    internal ThrowingGameObjectZones WithZone(ThrowingGameObjectZone zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (!zone.IsValid) throw new ArgumentOutOfRangeException(nameof(zone));
        return new([.. Zones.Where(item => item.Purpose != zone.Purpose).Append(zone).OrderBy(item => item.Purpose)]);
    }

    internal ThrowingGameObjectZones Remove(ThrowingGameZonePurpose purpose) =>
        Zones.Any(zone => zone.Purpose == purpose)
            ? new([.. Zones.Where(zone => zone.Purpose != purpose)])
            : this;
}
