using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal abstract class ThrowingGameCameraPlayback
{
    internal abstract FrameworkElement Viewport { get; }
    internal abstract Viewport3D ProjectionViewport { get; }
    internal abstract double ReleaseTime { get; }
    internal abstract double RigDuration { get; }
    internal virtual bool CanCapture => true;
    internal virtual int FootstepCount(double seconds) => 0;
    internal virtual double FlightUnits => 1;
    internal abstract void EnableEditor(Action<ThrowingGameCameraPose> edited, Action refreshCards);
    internal abstract void SetEditable(bool editable);
    internal abstract void ShowCamera(ThrowingGameCameraPose pose);
    internal abstract void Idle();
    internal abstract void Render(ThrowingGameStandTrial trial, double elapsed, double sampleElapsed);
    internal abstract ThrowingGameCameraPose DefaultPose(ThrowingGameCameraStage stage, ThrowingGameStandTrial? trial);

    internal virtual void RenderStage(ThrowingGameStandTrial trial, ThrowingGameCameraStage stage)
    {
        var time = ReleaseTime + (int)stage * .5 * trial.Flight.Time;
        Render(trial, time, time);
    }

    protected static Point3D SamplePosition(ThrowingGameLauncherTrial flight, double time)
    {
        var index = ThrowingGameStandSequence.SampleIndex(flight.Samples, time, static sample => sample.Time);
        return flight.Samples[Math.Max(0, index)].Pose.Transform(new Point3D());
    }
}

internal sealed class ThrowingGameTopCameraPlayback : ThrowingGameCameraPlayback
{
    private readonly ThrowingGameLauncherViewport _view;
    private readonly ThrowingGameStandSequence _sequence;
    private readonly ThrowingGameLauncherScene _scene;

    internal ThrowingGameTopCameraPlayback(ThrowingGameStandControl stand)
    {
        _scene = stand.CameraScene;
        _view = stand.CreateCameraView();
        _sequence = new(_view, stand.CameraAnimation, stand.CameraInstances);
    }

    internal override FrameworkElement Viewport => _view;
    internal override Viewport3D ProjectionViewport => _view.ProjectionViewport;
    internal override double ReleaseTime => _sequence.ReleaseTime;
    internal override int FootstepCount(double seconds) => _sequence.FootstepCount(seconds);
    internal override double RigDuration => _sequence.RigDuration;
    internal override void EnableEditor(Action<ThrowingGameCameraPose> edited, Action refreshCards) => _view.EnableCameraEditor(edited);
    internal override void SetEditable(bool editable) => _view.CanEditCamera = editable;
    internal override void ShowCamera(ThrowingGameCameraPose pose) => _view.ShowCamera(pose);
    internal override void Idle() => _sequence.Idle();
    internal override void Render(ThrowingGameStandTrial trial, double elapsed, double sampleElapsed) =>
        _sequence.Render(trial, elapsed, sampleElapsed);

    internal override ThrowingGameCameraPose DefaultPose(ThrowingGameCameraStage stage, ThrowingGameStandTrial? trial)
    {
        var travel = _scene.Target - _scene.Start;
        var width = Math.Max(travel.Length, _scene.ThrowerHeight * 4);
        var heading = Math.Atan2(-_scene.Forward.X, -_scene.Forward.Z);
        var midpoint = _scene.Start + travel * .5;
        var landing = _scene.Target;
        if (trial?.Flight is { Samples.Length: > 0 } flight)
        {
            midpoint = SamplePosition(flight, flight.Time * .5);
            landing = flight.Contact?.Point ?? SamplePosition(flight, flight.Time);
        }
        return stage switch
        {
            ThrowingGameCameraStage.Release => ThrowingGameCameraPose.At(_scene.Start + new Vector3D(0, _scene.ThrowerHeight * .65, 0),
                heading + .8, .30, Math.Max(.001, width * .58)),
            ThrowingGameCameraStage.Flight => ThrowingGameCameraPose.At(midpoint, heading + 1.15, 1.20, Math.Max(.001, width * 1.1)),
            _ => ThrowingGameCameraPose.At(landing, heading + .50, .68, Math.Max(.001, width * .65))
        };
    }
}

internal sealed class ThrowingGameSideCameraPlayback(ThrowingGameSideStandView stand) : ThrowingGameCameraPlayback
{
    internal override FrameworkElement Viewport => stand.Viewport;
    internal override Viewport3D ProjectionViewport => stand.Viewport.ProjectionViewport;
    internal override double ReleaseTime => .35;
    internal override double FlightUnits => stand.Units;
    internal override double RigDuration => ReleaseTime + .56;
    internal override bool CanCapture => stand.Viewport.HasSceneTextures;
    internal override void EnableEditor(Action<ThrowingGameCameraPose> edited, Action refreshCards)
    {
        stand.Viewport.EnableCameraEditor(edited);
        stand.Viewport.SceneTexturesChanged += refreshCards;
    }

    internal override void SetEditable(bool editable) => stand.Viewport.CanEditCamera = editable;
    internal override void ShowCamera(ThrowingGameCameraPose pose) => stand.Viewport.ShowCamera(pose);
    internal override void Idle() => stand.Idle();
    internal override void Render(ThrowingGameStandTrial trial, double elapsed, double sampleElapsed) =>
        stand.Render(trial, elapsed - ReleaseTime, sampleElapsed - ReleaseTime);

    internal override void RenderStage(ThrowingGameStandTrial trial, ThrowingGameCameraStage stage)
    {
        if (stage == ThrowingGameCameraStage.Release) Render(trial, 0, 0);
        else base.RenderStage(trial, stage);
    }

    internal override ThrowingGameCameraPose DefaultPose(ThrowingGameCameraStage stage, ThrowingGameStandTrial? trial)
    {
        var scene = stand.Scene;
        var start = scene.Foot(stand.Setup) + new Vector3D(0, scene.BaseHeight + .12 * scene.ShovelLength, 0);
        var travel = stand.Target.Center - start;
        var width = Math.Max(travel.Length, scene.ShovelLength * 3);
        var yaw = stand.Setup.FacesLeft ? .70 : -.70;
        var midpoint = start + travel * .5;
        var landing = stand.Target.Center;
        if (trial?.Flight is { Samples.Length: > 0 } flight)
        {
            midpoint = SamplePosition(flight, flight.Time * .5);
            landing = flight.Contact?.Point ?? SamplePosition(flight, flight.Time);
        }
        return stage switch
        {
            ThrowingGameCameraStage.Release => Pose(start, yaw, .27, .61),
            ThrowingGameCameraStage.Flight => Pose(midpoint, yaw * .58, .92, 1.12),
            _ => Pose(landing, yaw, .60, .65)
        };

        ThrowingGameCameraPose Pose(Point3D focus, double direction, double pitch, double framing) =>
            ThrowingGameCameraPose.At((Point3D)((Vector3D)focus * stand.Units), direction, pitch,
                Math.Max(.001, width * stand.Units * framing));
    }
}
