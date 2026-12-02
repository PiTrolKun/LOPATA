namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameCollisionObjectRelief
{
    internal static int Apply(int width, int height, float[] heights, byte[]? sky, byte[]? objects,
        float[]? measured, double spanX, double spanZ, CancellationToken token)
    {
        if (objects is null) return 0;
        var steps = new int[heights.Length];
        var ground = new float[heights.Length];
        var queue = new int[heights.Length];
        var count = 0;
        var step = Math.Min(spanX / (width - 1), spanZ / (height - 1));
        var fallbackLimit = .035 * Math.Min(spanX, spanZ);
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = 0; x < width; x++)
            {
                var index = y * width + x;
                if (!Covered(index)) continue;
                var samples = 0;
                double total = 0;
                if (x > 0) Include(index - 1);
                if (x + 1 < width) Include(index + 1);
                if (y > 0) Include(index - width);
                if (y + 1 < height) Include(index + width);
                if (samples == 0) continue;
                ground[index] = (float)(total / samples);
                steps[index] = 1;
                queue[count++] = index;

                void Include(int neighbor)
                {
                    if (Covered(neighbor) || (sky is not null && sky[neighbor] != 0) || !float.IsFinite(heights[neighbor])) return;
                    total += heights[neighbor];
                    samples++;
                }
            }
        }

        for (var read = 0; read < count; read++)
        {
            if ((read & 4095) == 0) token.ThrowIfCancellationRequested();
            var index = queue[read];
            var x = index % width;
            var y = index / width;
            if (x > 0) Extend(index - 1);
            if (x + 1 < width) Extend(index + 1);
            if (y > 0) Extend(index - width);
            if (y + 1 < height) Extend(index + width);

            void Extend(int neighbor)
            {
                if (!Covered(neighbor) || steps[neighbor] != 0) return;
                ground[neighbor] = ground[index];
                steps[neighbor] = steps[index] + 1;
                queue[count++] = neighbor;
            }
        }

        var raised = 0;
        for (var index = 0; index < heights.Length; index++)
        {
            if ((index & 4095) == 0) token.ThrowIfCancellationRequested();
            if (!Covered(index)) continue;
            var existing = heights[index];
            var observed = measured?[index] ?? float.NaN;
            float elevation;
            if (steps[index] > 0)
            {
                // A visible cutout has a shallow fallback based on the inward distance to its outline.
                var thickness = Math.Min(fallbackLimit, (steps[index] - .5) * step * .45);
                var baseline = ground[index];
                var estimate = float.IsFinite(observed) ? Math.Min(observed, baseline + fallbackLimit * 4) : baseline;
                elevation = (float)Math.Max(estimate, baseline + thickness);
            }
            else elevation = observed;
            if (!float.IsFinite(elevation) || (float.IsFinite(existing) && elevation <= existing)) continue;
            heights[index] = elevation;
            raised++;
        }
        return raised;

        bool Covered(int index) => objects[index] != 0 && (sky is null || sky[index] == 0);
    }
}
