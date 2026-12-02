namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameLauncherSettings(double ForceKgf = 20, double RunBoostPercent = 30)
{
    internal const double MaximumForce = 100;
    internal const double MaximumBoost = 30;
    internal const double PushSeconds = .18;
    internal const double Gravity = 9.81;

    internal bool IsValid => ForceKgf is >= 0 and <= MaximumForce && RunBoostPercent is >= 0 and <= MaximumBoost;

    internal double BoostAt(double runningSpeed) =>
        RunBoostPercent * Math.Clamp(runningSpeed / ThrowingGameLauncherRun.SpeedLimit, 0, 1);

    internal double ReleaseSpeed(double massKg, double boostPercent) =>
        ForceKgf * (1 + boostPercent / 100) * Gravity * PushSeconds / massKg;
}
