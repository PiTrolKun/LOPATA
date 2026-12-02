using System.Text.Json.Serialization;
using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameProjectilePoint(double X = .015, double Y = .275, double Z = 0)
{
    [JsonIgnore]
    internal bool IsValid => X is >= -.20 and <= .26 && Y is >= 0 and <= .96 && Z is >= -.045 and <= .045;
    internal Point3D ToPoint() => new(X, Y, Z);
}

internal sealed record ThrowingGameProjectileTextures(string Metal, string Wood,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int Atlas = 0);

internal sealed record ThrowingGameProjectileSettings
{
    public ThrowingGameProjectilePoint Center { get; init; } = new();
    public double MassKg { get; init; } = 10.1;
    public int BladeDurability { get; init; } = 100;
    public int HandleDurability { get; init; } = 60;
    public int ContactDamage { get; init; } = 1;
    public double GuaranteedDeviation { get; init; } = 10;
    public double ChanceAtThreshold { get; init; } = 90;
    public ThrowingGameProjectileTextures? Textures { get; init; }

    [JsonIgnore]
    internal bool IsValid => Center is { IsValid: true } && MassKg is >= .01 and <= 10000
        && BladeDurability is >= 1 and <= 100000 && HandleDurability is >= 1 and <= 100000
        && ContactDamage is >= 0 and <= 100000 && GuaranteedDeviation is >= 0 and < 90
        && ChanceAtThreshold is >= 0 and <= 100;

    internal double PenetrationChance(double deviation)
    {
        if (deviation is < 0 or >= 90 || !double.IsFinite(deviation)) return 0;
        if (deviation <= 1e-8 || deviation + 1e-9 < GuaranteedDeviation) return 1;
        return ChanceAtThreshold / 100 * (90 - deviation) / (90 - GuaranteedDeviation);
    }
}
