namespace AIHub.Controls;

internal sealed class ScenarioTagPlanetOrbit
{
    internal const double AutoSpeed = .10;
    internal const double CoastTime = 1.50;
    private const double ReturnTime = 1.65;
    private const double MaxThrowSpeed = 5;

    private double _yawSpeed;
    private double _pitchSpeed;

    internal double ThrowSpeed => Math.Sqrt(_yawSpeed * _yawSpeed + _pitchSpeed * _pitchSpeed);

    internal void ResetThrow() => (_yawSpeed, _pitchSpeed) = (0, 0);

    internal void SampleDrag(double yawDelta, double pitchDelta, double seconds)
    {
        var duration = Math.Max(seconds, .008);
        _yawSpeed = Blend(_yawSpeed, yawDelta, duration);
        _pitchSpeed = Blend(_pitchSpeed, pitchDelta, duration);
    }

    internal void Release(double secondsSinceMovement, bool wasDrag)
    {
        if (!wasDrag || secondsSinceMovement > .12) ResetThrow();
        if (Math.Abs(_yawSpeed) < .35) _yawSpeed = 0;
        if (Math.Abs(_pitchSpeed) < .35) _pitchSpeed = 0;
    }

    internal (double Yaw, double Pitch) Advance(double yaw, double pitch, double seconds)
    {
        var decay = Math.Exp(-seconds / CoastTime);
        var coast = CoastTime * (1 - decay);
        yaw += AutoSpeed * seconds + _yawSpeed * coast;
        pitch = Math.IEEERemainder(pitch + _pitchSpeed * coast, Math.Tau);
        pitch *= Math.Exp(-seconds / ReturnTime);
        _yawSpeed *= decay;
        _pitchSpeed *= decay;
        if (Math.Abs(pitch) < .002 && Math.Abs(_pitchSpeed) < .01) pitch = 0;
        return (Math.IEEERemainder(yaw, Math.Tau), pitch);
    }

    private static double Blend(double previous, double delta, double seconds) =>
        .35 * previous + .65 * Math.Clamp(delta / seconds, -MaxThrowSpeed, MaxThrowSpeed);
}
