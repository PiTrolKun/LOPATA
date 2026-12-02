using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameStandPart(Guid Id, Guid PartId, double U, double V, double Yaw = 0, bool Fixed = false)
{
    internal const int MaximumPlacements = 64;

    internal bool IsValid => Id != Guid.Empty && PartId != Guid.Empty
        && U is >= 0 and <= 1 && V is >= 0 and <= 1 && Yaw is >= -180 and <= 180;

    internal static bool AreValid(ThrowingGameStandPart[] placements) => placements is { Length: <= MaximumPlacements }
        && placements.All(item => item is { IsValid: true })
        && placements.Select(item => item.Id).Distinct().Count() == placements.Length;
}

internal sealed record ThrowingGameStandInstance(ThrowingGameStandPart Placement, ThrowingGamePart Part, Matrix3D Pose);

internal sealed record ThrowingGameStandFrame(double Time, Matrix3D[] Parts);

internal enum ThrowingGameStandHit { None, Direct, Chain }

internal sealed record ThrowingGameStandTrial(ThrowingGameLauncherTrial Flight, ThrowingGameStandFrame[] Frames,
    ThrowingGameStandHit Hit, int Points, int? FirstPart, int? LastPart, double? EmbedChance)
{
    internal double CannonPower { get; init; }
    internal double? TargetHitTime { get; init; }
    internal int ParticipatingParts { get; init; }
    internal double[] PartImpactTimes { get; init; } = [];
}
