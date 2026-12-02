using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal readonly record struct ThrowingGameTrialLaunch(Point3D Floor, Point3D Center, Vector3D Velocity, double Radius);

internal sealed record ThrowingGameTrialForecast(IReadOnlyList<Point3D> Points, Point3D? FirstContact, bool Escaped);

internal sealed partial class ThrowingGameTrialSimulation
{
    private const int MaximumForecastTicks = 2400;

    internal ThrowingGameTrialForecast? Predict(ThrowingGameTrialLaunch launch)
    {
        var prediction = new ThrowingGameTrialSimulation(new(), _view, _contact, _escapeDistance, _gravityOrientation,
            _outsideScene, _useSideDepth)
        {
            _gravity = _gravity,
            _up = _up,
            _rotation = _rotation
        };
        foreach (var previous in _balls) prediction._balls.Add(previous.Copy());
        if (!prediction.TryFire(launch)) return null;

        var ball = prediction._balls[^1];
        if (ball.Escaped) return new([], null, Escaped: true);
        List<Point3D> points = [ball.Position];
        for (var tick = 0; tick < MaximumForecastTicks && ball.IsActive; tick++)
        {
            prediction.Step();
            if (ball.FirstContact is { } contact)
            {
                points.Add(contact);
                break;
            }
            if (_outsideScene is not null && ball.Escaped) break;
            points.Add(ball.Position);
        }
        return new(points, ball.FirstContact, ball.Escaped);
    }
}
