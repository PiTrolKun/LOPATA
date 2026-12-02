using System.Windows.Media;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Color = System.Windows.Media.Color;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameCannonModel
{
    private static readonly Material GlowGeometryMaterial = ThrowingGameLauncherRig.Surface(255, 255, 255, 1);
    private static readonly Vector3D Roll = new(0, 0, 1);
    private readonly ThrowingGameCannon _scene;
    private readonly MatrixTransform3D _base = new();
    private readonly MatrixTransform3D _barrel = new();
    private readonly MatrixTransform3D _shovel = new();
    private readonly MatrixTransform3D _flash = new();
    private readonly MatrixTransform3D _smoke = new();
    private readonly Model3DGroup _shot = new();
    private readonly SolidColorBrush _flashBrush = new(Color.FromRgb(255, 213, 106));
    private readonly SolidColorBrush _smokeBrush = new(Color.FromRgb(196, 209, 222));
    private readonly ThrowingGameCannonArtwork _artwork;
    private ThrowingGameCannonStyle _style;

    internal ThrowingGameCannonModel(ThrowingGameCannon scene, Model3D shovel)
    {
        _scene = scene;
        Units = ThrowingGameSideSceneViewport.WidthInScene / scene.Surface.SpanX;
        var world = Matrix3D.Identity;
        world.Scale(new(Units, Units, Units));
        _artwork = new(scene.BarrelLength, scene.BaseHeight, scene.ModelScale * .06);
        _artwork.Carriage.Transform = _base;
        _artwork.Barrel.Transform = _barrel;
        _shot.Children.Add(new Model3DGroup { Children = { shovel }, Transform = _shovel });
        var flash = new Model3DGroup { Transform = _flash, Children = { Glow(new EmissiveMaterial(_flashBrush)) } };
        var smoke = new Model3DGroup { Transform = _smoke, Children = { Glow(new DiffuseMaterial(_smokeBrush)) } };
        Visual = new Model3DGroup
        {
            Transform = new MatrixTransform3D(world),
            Children = { _artwork.Carriage, _artwork.Barrel, _shot, flash, smoke }
        };
    }

    internal Model3DGroup Visual { get; }
    internal double Units { get; }

    internal void Render(ThrowingGameCannonSettings settings, double angle, double seconds, Matrix3D? projectile, bool hideProjectile,
        Vector3D? heading = null)
    {
        if (_style != settings.Style)
        {
            _style = settings.Style;
            _artwork.SetStyle(_style);
        }
        var foot = _scene.Foot(settings, ThrowingGameCannon.RecoilAt(seconds) * .10 * _scene.BarrelLength);
        var planar = ThrowingGameCannon.Facing(settings, angle);
        var bearing = ThrowingGameCannon.AimRotation(settings, heading);
        var turn = Matrix3D.Identity;
        turn.Rotate(bearing);
        var axis = turn.Transform(planar);
        var muzzle = _scene.Muzzle(foot, axis);
        var basePose = Matrix3D.Identity;
        basePose.Rotate(bearing);
        basePose.Translate((Vector3D)foot);
        _base.Matrix = basePose;
        var barrelPose = Matrix3D.Identity;
        barrelPose.Rotate(new Quaternion(Roll, Math.Atan2(planar.Y, planar.X) * 180 / Math.PI));
        barrelPose.Rotate(bearing);
        barrelPose.Translate((Vector3D)foot + new Vector3D(0, _scene.BaseHeight, 0));
        _barrel.Matrix = barrelPose;
        var shovelPose = projectile ?? _scene.LoadedShovel(muzzle, planar, bearing);
        if (hideProjectile) shovelPose.ScaleAt(new(0, 0, 0), muzzle);
        _shovel.Matrix = shovelPose;

        var initialAxis = turn.Transform(ThrowingGameCannon.Facing(settings, settings.Angle));
        var origin = _scene.Muzzle(_scene.Foot(settings), initialAxis);
        var flash = seconds is >= 0 and < .095 ? 1 - seconds / .095 : 0;
        var smoke = seconds is >= 0 and < .40 ? Math.Min(1, seconds / .04) * (1 - seconds / .40) : 0;
        Effect(_flash, _flashBrush, muzzle + axis * (.12 * _scene.BarrelLength), flash, .21);
        Effect(_smoke, _smokeBrush, origin + new Vector3D(initialAxis.X * .12, .38, initialAxis.Z * .12) * (seconds * _scene.BarrelLength),
            smoke * .58, .13 + .47 * Math.Clamp(seconds, 0, .40));
    }

    private void Effect(MatrixTransform3D transform, SolidColorBrush brush, Point3D point, double opacity, double relativeSize)
    {
        brush.Opacity = opacity;
        var size = opacity > 0 ? relativeSize * _scene.BarrelLength : 0;
        var matrix = Matrix3D.Identity;
        matrix.Scale(new(size, size, size));
        matrix.Translate((Vector3D)point);
        transform.Matrix = matrix;
    }

    private static GeometryModel3D Glow(Material material)
    {
        var geometry = ThrowingGameLauncherRig.Rod(new(0, -.85, 0), new(0, .85, 0), 1, GlowGeometryMaterial).Geometry;
        return ThrowingGameProjectileModel.Surface((MeshGeometry3D)geometry, material);
    }

}
