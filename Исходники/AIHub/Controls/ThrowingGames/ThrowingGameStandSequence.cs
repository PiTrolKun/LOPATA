using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameStandSequence(ThrowingGameLauncherViewport view, ThrowingGameLauncherAnimation animation,
    ThrowingGameStandInstance[] instances)
{
    private const ThrowingGameLauncherPlayback Mode = ThrowingGameLauncherPlayback.Combined;
    private int _partSample = -1;

    internal ThrowingGameStandInstance[] Instances { get; set; } = instances;
    internal double ReleaseTime => animation.ReleaseTime(Mode);
    internal int FootstepCount(double seconds) => animation.FootstepCount(seconds);
    internal double RigDuration => animation.Duration(Mode);

    internal void Idle()
    {
        var frame = animation.Sample(0, 0, Mode);
        view.Update(frame, frame.ShovelPose, animation.ModelScale);
        view.UpdateParts(Instances.Select(instance => instance.Pose).ToArray());
        _partSample = -1;
    }

    internal void Render(ThrowingGameStandTrial trial, double rigElapsed, double sampleElapsed)
    {
        var flight = trial.Flight;
        var sinceRelease = sampleElapsed - ReleaseTime;
        var frame = animation.Sample(rigElapsed, flight.Angle, Mode, flight.Heading);
        var shovel = frame.ShovelPose;
        if (sinceRelease >= -1e-8 && flight.Samples.Length > 0)
            shovel = flight.Samples[Math.Max(0, SampleIndex(flight.Samples, sinceRelease, static sample => sample.Time))].Pose;
        view.Update(frame, shovel, animation.ModelScale);
        var partSample = SampleIndex(trial.Frames, sinceRelease, static sample => sample.Time);
        if (_partSample == partSample) return;
        view.UpdateParts(partSample < 0 ? Instances.Select(instance => instance.Pose).ToArray() : trial.Frames[partSample].Parts);
        _partSample = partSample;
    }

    internal static double LastAction(ThrowingGameStandTrial trial) => Math.Max(trial.Flight.Time,
        trial.Frames.Length == 0 ? 0 : trial.Frames[^1].Time);

    internal static int SampleIndex<T>(T[] frames, double time, Func<T, double> at)
    {
        var begin = 0;
        var end = frames.Length;
        while (begin < end)
        {
            var middle = begin + (end - begin) / 2;
            if (at(frames[middle]) <= time + 1e-8) begin = middle + 1;
            else end = middle;
        }
        return begin - 1;
    }
}
