using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameSideStandView
{
    private readonly ThrowingGameCannonModel _cannon;
    private readonly Func<ThrowingGameSideStandView> _createPreview;
    private Matrix3D[] _initialPartPoses = [];
    private int _partSample = -1;

    internal ThrowingGameSideStandView(ThrowingGameCannonStageContext context, ThrowingGameCannonSettings setup,
        Point3D anchor, ThrowingGameRoundTarget target, ThrowingGameRoundTargetSettings settings, BitmapSource? image)
    {
        Scene = context.Scene;
        Setup = setup;
        Target = target;
        _createPreview = () => new(context, setup, anchor, target, settings, image);
        _cannon = new(Scene, context.Appearance);
        Viewport.SetScene(context.Frame, Scene.Surface.SideAssembly!);
        Viewport.SetSceneActor(_cannon.Visual, Scene.Foot(setup).Z * _cannon.Units);
        var face = ThrowingGameRoundTargetModel.Create(target.Center, target.Normal, target.Radius, target.Thickness,
            image, settings.Stretch, settings.Zoom, settings.OffsetX, settings.OffsetY);
        var mount = ThrowingGameLauncherRig.Surface(93, 72, 53, 10);
        var under = target.Center - new Vector3D(0, target.Radius * .65, 0);
        var units = _cannon.Units;
        Viewport.SetSceneTarget(new Model3DGroup
        {
            Transform = new ScaleTransform3D(units, units, units),
            Children = { ThrowingGameLauncherRig.Rod(anchor, under, target.Radius * .065, mount), face }
        }, target.Center.Z * units);
    }

    internal ThrowingGameSideSceneViewport Viewport { get; } = new();
    internal ThrowingGameCannon Scene { get; }
    internal ThrowingGameCannonSettings Setup { get; }
    internal ThrowingGameRoundTarget Target { get; }
    internal double Units => _cannon.Units;
    internal ThrowingGameSideStandView CreatePreview() => _createPreview();

    internal void SetParts(ThrowingGameStandInstance[] instances, Func<string, BitmapSource?> resolveTexture, int selected)
    {
        _initialPartPoses = instances.Select(instance => instance.Pose).ToArray();
        Viewport.SetStandParts(instances, resolveTexture, _cannon.Units, selected);
    }

    internal void Idle()
    {
        _cannon.Render(Setup, Setup.Angle, -1, null, hideProjectile: false);
        Viewport.UpdateStandParts(_initialPartPoses);
        _partSample = -1;
    }

    internal Point3D AimForGame(double elevation, Vector3D heading)
    {
        _cannon.Render(Setup, elevation, -1, null, hideProjectile: false, heading);
        var direction = ThrowingGameLauncherAnimation.Aim(heading, elevation);
        var muzzle = Scene.Muzzle(Scene.Foot(Setup), direction);
        return (Point3D)((Vector3D)muzzle * Units);
    }

    internal bool Render(ThrowingGameStandTrial trial, double elapsed)
    {
        Render(trial, elapsed, elapsed);
        return elapsed >= Math.Max(.56, ThrowingGameStandSequence.LastAction(trial));
    }

    internal void Render(ThrowingGameStandTrial trial, double cannonElapsed, double sampleElapsed)
    {
        var flight = trial.Flight;
        var shot = Setup with { Angle = flight.Angle, Power = trial.CannonPower };
        var sample = ThrowingGameStandSequence.SampleIndex(flight.Samples, sampleElapsed, static item => item.Time);
        var angle = cannonElapsed < 0 ? shot.Angle : ThrowingGameCannon.BarrelAngleAt(shot.Angle, cannonElapsed);
        _cannon.Render(shot, angle, cannonElapsed, sample >= 0 ? flight.Samples[sample].Pose : null,
            flight.Result == ThrowingGameLauncherResult.Exit && sampleElapsed >= flight.Time, flight.Heading);
        var part = ThrowingGameStandSequence.SampleIndex(trial.Frames, sampleElapsed, static frame => frame.Time);
        if (part != _partSample)
        {
            Viewport.UpdateStandParts(part >= 0 ? trial.Frames[part].Parts : _initialPartPoses);
            _partSample = part;
        }
    }
}
