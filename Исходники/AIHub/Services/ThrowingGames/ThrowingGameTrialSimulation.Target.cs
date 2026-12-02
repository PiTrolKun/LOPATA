using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameTargetShot(ThrowingGameTrialLaunch Launch, ThrowingGameTrialForecast Forecast,
    Point3D TargetCenter);

internal sealed partial class ThrowingGameTrialSimulation
{
    private const int TargetFlightOptions = 28;

    internal ThrowingGameTargetShot? FindTargetShot(ThrowingGameTrialLaunch origin, Point3D goal, double sceneScale,
        Func<Point3D, double, ThrowingGameTrialContact?>? targetSurface = null)
    {
        if (_balls.Count >= MaximumBalls || !Finite(origin.Floor) || !Finite(origin.Center) || !Finite(goal)
            || !(origin.Radius > 0) || !double.IsFinite(origin.Radius) || !(sceneScale > 0) || !double.IsFinite(sceneScale))
            return null;

        targetSurface ??= _contact;
        Point3D destination;
        if (_view == ThrowingGamePerspective.Side)
        {
            if (PlanarSide) goal.Z = 0;
            destination = goal;
            if (targetSurface(goal, origin.Radius) is { Depth: > 0 } contact)
                destination += contact.Depth * contact.Normal;
            if (PlanarSide) destination.Z = 0;
        }
        else
        {
            if (FindTargetSupport(goal, origin.Radius, sceneScale, targetSurface) is not { } support) return null;
            destination = support;
        }

        var displacement = destination - origin.Center;
        if (PlanarSide) displacement.Z = 0;
        var distance = displacement.Length;
        if (!double.IsFinite(distance)) return null;

        // Search from shorter throws to higher arcs. The apex limit scales with the scene.
        var naturalTime = Math.Sqrt(2 * distance / Gravity);
        var shortest = Math.Clamp(.55 * naturalTime, TickSeconds, MaximumForecastTicks * TickSeconds);
        var longest = Math.Clamp(Math.Sqrt(24 * Math.Max(sceneScale, distance) / Gravity),
            shortest, MaximumForecastTicks * TickSeconds);
        var preferredError = .5 * origin.Radius;
        var bestErrorSquared = double.PositiveInfinity;
        ThrowingGameTargetShot? best = null;
        var latestOption = TargetFlightOptions - 1;
        var previousTicks = 0;
        for (var option = 0; option <= latestOption; option++)
        {
            var fraction = option / (TargetFlightOptions - 1d);
            var ticks = (int)Math.Ceiling(shortest * Math.Pow(longest / shortest, fraction) / TickSeconds);
            if (ticks == previousTicks) continue;
            previousTicks = ticks;
            var time = ticks * TickSeconds;
            // Semi-implicit physics adds a small extra drop, bounded by half a tick of acceleration.
            var velocity = displacement / time - .5 * (time + .5 * TickSeconds) * _gravity;
            var launch = origin with { Velocity = velocity };
            if (CheckTargetShot(launch, goal, destination, targetSurface) is not { } forecast) continue;
            var result = new ThrowingGameTargetShot(launch, forecast, destination);
            if (_view == ThrowingGamePerspective.Side) return result;
            if (forecast.FirstContact is not { } contact) continue;

            var errorSquared = (contact - destination).LengthSquared;
            if (errorSquared <= preferredError * preferredError) return result;
            if (errorSquared >= bestErrorSquared) continue;
            if (best is null) latestOption = Math.Min(latestOption, option + 6);
            best = result;
            bestErrorSquared = errorSquared;
        }

        return best;
    }

    internal ThrowingGameTrialForecast? CheckTargetShot(ThrowingGameTrialLaunch launch, Point3D goal,
        Point3D targetCenter, Func<Point3D, double, ThrowingGameTrialContact?>? targetSurface = null)
    {
        if (!Finite(goal) || Predict(launch) is not { } forecast) return null;

        var radius = launch.Radius;
        if (_view != ThrowingGamePerspective.Side)
        {
            if (forecast.FirstContact is not { } contact || !Finite(targetCenter)) return null;
            var error = contact - targetCenter;
            var heightError = Vector3D.DotProduct(error, _up);
            var planarError = error - heightError * _up;
            if (planarError.LengthSquared >= radius * radius || Math.Abs(heightError) > .65 * radius) return null;
            targetSurface ??= _contact;
            return targetSurface(contact - .15 * radius * _up, radius) is { Depth: > 0 } terrain
                && Vector3D.DotProduct(terrain.Normal, _up) > .05 ? forecast : null;
        }

        if (forecast.Points.Count == 0) return null;
        if (PlanarSide) goal.Z = 0;
        var toleranceSquared = 1.1 * radius * (1.1 * radius);
        var previous = forecast.Points[0];
        foreach (var point in forecast.Points)
        {
            var step = point - previous;
            var fraction = step.LengthSquared > 0
                ? Math.Clamp(Vector3D.DotProduct(goal - previous, step) / step.LengthSquared, 0, 1)
                : 0;
            if ((previous + fraction * step - goal).LengthSquared <= toleranceSquared) return forecast;
            previous = point;
        }

        return null;
    }

    private Point3D? FindTargetSupport(Point3D goal, double radius, double sceneScale,
        Func<Point3D, double, ThrowingGameTrialContact?> targetSurface)
    {
        // A point sample can fall in a narrow gap that a whole ball cannot fit into.
        // Lower the sphere along the marker's vertical until the first terrain support.
        var maximumHeight = Math.Min(3 * sceneScale, 128 * radius);
        var sampleCount = (int)Math.Clamp(Math.Ceiling(2 * (maximumHeight / radius)), 1, 256);
        var above = maximumHeight;
        for (var sample = 0; sample <= sampleCount; sample++)
        {
            var height = maximumHeight * (1 - sample / (double)sampleCount);
            if (SupportedAt(height))
            {
                for (var pass = 0; pass < 8; pass++)
                {
                    var middle = (height + above) / 2;
                    if (SupportedAt(middle)) height = middle;
                    else above = middle;
                }

                return goal + above * _up;
            }

            above = height;
        }

        return null;

        bool SupportedAt(double height) => targetSurface(goal + height * _up, radius) is { Depth: > 0 } support
            && Vector3D.DotProduct(support.Normal, _up) > .05;
    }
}
