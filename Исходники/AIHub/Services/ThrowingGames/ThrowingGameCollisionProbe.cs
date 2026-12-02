namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameCollisionProbe
{
    private const int MaximumLongitudinalSteps = 16_384;
    private const int MaximumLateralSteps = 24;

    internal static ThrowingGameTerrainSummary FromMesh(ThrowingGameTerrainResult terrain, ThrowingGameCollisionMesh mesh,
        CancellationToken token)
    {
        var summary = terrain.Summary;
        if (terrain.Camera.View != ThrowingGamePerspective.Top || mesh.TriangleCount == 0
            || summary.ProbeRadius is not { } radius || !double.IsFinite(radius) || radius <= 0
            || summary.Outcomes is not { Length: > 0 } trials
            || trials.Any(trial => trial is null || !double.IsFinite(trial.Apex) || trial.Apex < radius)
            || summary.Profile is not { Length: >= 2 and <= 1024 } originalProfile
            || summary.Crop is not [var left, var top, var width, var height] || width <= 0 || height <= 0
            || summary.SourceWidth <= 0 || summary.SourceHeight <= 0)
            return summary;

        var layout = terrain.Layout;
        if (!TryMap(layout.ShovelX, layout.ShovelY, out var startX, out var startZ)
            || !TryMap(layout.EnemyX, layout.EnemyY, out var targetX, out var targetZ))
            return summary;

        var dx = targetX - startX;
        var dz = targetZ - startZ;
        var length = Math.Sqrt(dx * dx + dz * dz);
        if (!double.IsFinite(length) || length < 1e-7) return summary;

        var alongX = dx / length;
        var alongZ = dz / length;
        var profile = new double?[originalProfile.Length];
        var clearances = new double[trials.Length];
        var firstContacts = new double[trials.Length];
        Array.Fill(clearances, double.PositiveInfinity);
        Array.Fill(firstContacts, double.PositiveInfinity);

        // Sweep triangle interiors and retain exact vertex peaks so a narrow obstacle can contribute between sweep steps.
        var step = Math.Min(mesh.SpanX, mesh.SpanZ) / (2 * mesh.LongestSampleAxis);
        var steps = (int)Math.Clamp(Math.Ceiling(length / step), profile.Length - 1d, MaximumLongitudinalSteps);
        var sideSteps = (int)Math.Clamp(Math.Ceiling(radius / step), 1d, MaximumLateralSteps);
        for (var index = 0; index <= steps; index++)
        {
            if ((index & 127) == 0) token.ThrowIfCancellationRequested();
            var fraction = (double)index / steps;
            var x = startX + dx * fraction;
            var z = startZ + dz * fraction;
            for (var side = -sideSteps; side <= sideSteps; side++)
            {
                var lateral = radius * side / sideSteps;
                if (mesh.TryGetHeight(x - alongZ * lateral, z + alongX * lateral, out var elevation))
                    AddSample(fraction, lateral, elevation);
            }
        }

        var vertices = mesh.Vertices;
        for (var index = 0; index < vertices.Length; index++)
        {
            if ((index & 4095) == 0) token.ThrowIfCancellationRequested();
            var vertex = vertices[index];
            var x = vertex.X - startX;
            var z = vertex.Z - startZ;
            var lateral = -x * alongZ + z * alongX;
            var fraction = (x * alongX + z * alongZ) / length;
            if (Math.Abs(lateral) <= radius && fraction is >= 0 and <= 1)
                AddSample(fraction, lateral, vertex.Y);
        }

        var outcomes = new ThrowingGameTerrainTrial[trials.Length];
        for (var index = 0; index < outcomes.Length; index++)
        {
            var contact = double.IsFinite(firstContacts[index]);
            outcomes[index] = new(trials[index].Apex, contact,
                double.IsFinite(clearances[index]) ? clearances[index] : null,
                contact ? firstContacts[index] : null);
        }
        return summary with { Profile = profile, Length = length, Outcomes = outcomes };

        bool TryMap(double imageX, double imageY, out double x, out double z)
        {
            var u = (imageX * summary.SourceWidth - left) / width;
            var v = (imageY * summary.SourceHeight - top) / height;
            x = (u - .5) * mesh.SpanX;
            z = (v - .5) * mesh.SpanZ;
            return u is >= 0 and <= 1 && v is >= 0 and <= 1;
        }

        void AddSample(double fraction, double lateral, double elevation)
        {
            var bin = (int)Math.Round(fraction * (profile.Length - 1));
            if (profile[bin] is not { } peak || elevation > peak) profile[bin] = elevation;
            if (fraction is <= 0 or >= 1) return;
            var lateralFraction = lateral / radius;
            var reach = radius * Math.Sqrt(Math.Max(0, 1 - lateralFraction * lateralFraction));
            var arc = 4 * fraction * (1 - fraction);
            for (var index = 0; index < trials.Length; index++)
            {
                var clearance = radius + arc * (trials[index].Apex - radius) - elevation - reach;
                clearances[index] = Math.Min(clearances[index], clearance);
                if (clearance <= 0) firstContacts[index] = Math.Min(firstContacts[index], fraction);
            }
        }
    }
}
