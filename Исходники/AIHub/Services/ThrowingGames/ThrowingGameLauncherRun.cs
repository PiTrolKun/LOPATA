namespace AIHub.Services.ThrowingGames;

internal sealed class ThrowingGameLauncherRun
{
    internal const double SpeedLimit = 4.5;
    private const double Acceleration = 4.2;
    private const double Braking = 8.5;
    private readonly double _accelerating;
    private readonly double _cruising;
    private readonly double _atCruise;

    internal ThrowingGameLauncherRun(double available)
    {
        Distance = Math.Max(0, available);
        SpeedAtRelease = Math.Min(SpeedLimit, Math.Sqrt(2 * Distance / (1 / Acceleration + 1 / Braking)));
        _accelerating = SpeedAtRelease / Acceleration;
        _atCruise = .5 * Acceleration * _accelerating * _accelerating;
        var brakingDistance = SpeedAtRelease * SpeedAtRelease / (2 * Braking);
        _cruising = SpeedAtRelease > 0 ? Math.Max(0, Distance - _atCruise - brakingDistance) / SpeedAtRelease : 0;
        ReleaseTime = _accelerating + _cruising;
        ReleaseDistance = Distance - brakingDistance;
        StopTime = ReleaseTime + SpeedAtRelease / Braking;
    }

    internal double Distance { get; }
    internal double ReleaseTime { get; }
    internal double ReleaseDistance { get; }
    internal double StopTime { get; }
    internal double SpeedAtRelease { get; }

    internal (double Distance, double Speed) Sample(double seconds)
    {
        if (seconds <= 0) return (0, 0);
        if (seconds < _accelerating) return (.5 * Acceleration * seconds * seconds, Acceleration * seconds);
        if (seconds < ReleaseTime) return (_atCruise + SpeedAtRelease * (seconds - _accelerating), SpeedAtRelease);
        if (seconds >= StopTime) return (Distance, 0);
        var braking = seconds - ReleaseTime;
        return (ReleaseDistance + SpeedAtRelease * braking - .5 * Braking * braking * braking, SpeedAtRelease - Braking * braking);
    }
}
