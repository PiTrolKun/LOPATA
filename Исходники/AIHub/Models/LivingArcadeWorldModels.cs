using System.Text.Json.Serialization;

namespace AIHub.Models;

public sealed partial record LivingArcadeLevel
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<LivingArcadeRoadPiece>? RoadPieces { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RestoreHeroHealthOnEntry { get; set; }
}

public sealed partial record LivingArcadeEnemyState
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? DepthMotion { get; set; }
}

public sealed partial record LivingArcadeEnemyDefinition
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Courier { get; set; }
}

public sealed partial record LivingArcadeEntityView
{
    public bool Courier { get; init; }
}

public sealed partial record LivingArcadeSnapshot
{
    public IReadOnlyList<LivingArcadeRoadView> Road { get; init; } = [];
    public IReadOnlyList<LivingArcadeExplosionView> Explosions { get; init; } = [];
    public IReadOnlyList<LivingArcadeBombView> Bombs { get; init; } = [];
}

public sealed record LivingArcadeRoadPiece
{
    public double At { get; set; }
    public double X { get; set; } = .2;
    public double Width { get; set; } = .15;
    public double Depth { get; set; } = .055;
    public string Kind { get; set; } = "cover";
    public double Health { get; set; } = 8;
    public double Damage { get; set; } = 12;
}

public sealed record LivingArcadeRoadView(double X, double Y, double Width, double Depth, string Kind,
    double HealthFraction)
{
    public int Variant { get; init; }
}

public sealed record LivingArcadeExplosionView(int Id, double X, double Y, double Radius, double Intensity, double Age);

public sealed record LivingArcadeBombView(double X, double Y, double Age, double? SecondsUntilExplosion);
