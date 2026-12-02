namespace AIHub.Services.ThrowingGames;

/// <summary>Continues a verified flat support through missing samples next to visible geometry.</summary>
internal static class ThrowingGameCollisionSupportRepair
{
    private const double MinimumSupportFraction = .025;
    private const double MinimumLevelFraction = .85;
    private const double LevelTolerance = .001;
    private const double SupportGapWidth = .07;
    private const double SeamGapWidth = .03;
    private const double SupportEvidenceTolerance = .03;
    private const double MinimumObstacleRise = .01;
    private const double SeamToleranceBelow = .04;
    private const double SeamToleranceAbove = .055;

    private enum GapKind : byte { None, Seam, Level }
    private readonly record struct Candidate(float Height, float Weight, GapKind Kind);

    internal static int Repair(int width, int height, float[] heights, byte[]? sky,
        byte[]? support, byte[]? obstacle, float[]? observedElevation, double spanX, double spanZ,
        CancellationToken token)
    {
        if (width < 3 || height < 3 || support is not { } supportMask || observedElevation is not { } observed)
            return 0;
        var shorterSpan = Math.Min(spanX, spanZ);
        if (!double.IsFinite(shorterSpan) || shorterSpan <= 0) return 0;
        var levelTolerance = shorterSpan * LevelTolerance;
        var supportCount = 0;
        var levelCount = 0;
        var missingCount = 0;
        for (var row = 0; row < height; row++)
        {
            token.ThrowIfCancellationRequested();
            for (var index = row * width; index < (row + 1) * width; index++)
            {
                if (IsSky(index)) continue;
                if (float.IsNaN(heights[index])) missingCount++;
                if (supportMask[index] == 0 || !float.IsFinite(heights[index])) continue;
                supportCount++;
                if (IsLevelSupport(index)) levelCount++;
            }
        }
        if (missingCount == 0 || supportCount < Math.Max(32, heights.Length * MinimumSupportFraction)
            || levelCount < supportCount * MinimumLevelFraction)
            return 0;

        var outside = new bool[heights.Length];
        ThrowingGameCollisionGapStitcher.MarkOutside(width, height, heights, sky, outside, token);
        var candidates = new Candidate[heights.Length];
        Collect(height, width, width, 1, spanX / shorterSpan / (width - 1));
        Collect(width, height, 1, width, spanZ / shorterSpan / (height - 1));

        // All eligibility and interpolation read the original contour, not the candidate patches.
        token.ThrowIfCancellationRequested();
        var restored = 0;
        for (var index = 0; index < candidates.Length; index++)
        {
            if (candidates[index].Kind == GapKind.None) continue;
            heights[index] = candidates[index].Height;
            restored++;
        }
        return restored;

        bool IsSky(int index) => sky is not null && sky[index] != 0;
        bool IsLevelSupport(int index) => supportMask[index] != 0 && Math.Abs(heights[index]) <= levelTolerance;
        bool IsRaisedObstacle(int index) => obstacle is not null && obstacle[index] != 0
            && heights[index] >= shorterSpan * MinimumObstacleRise;

        void Collect(int lines, int samples, int lineStride, int sampleStride, double step)
        {
            var levelWidth = Math.Max(1, (int)(SupportGapWidth / step));
            var seamWidth = Math.Max(1, (int)(SeamGapWidth / step));
            for (var line = 0; line < lines; line++)
            {
                token.ThrowIfCancellationRequested();
                var start = line * lineStride;
                var previous = -1;
                for (var current = 0; current < samples; current++)
                {
                    var end = start + current * sampleStride;
                    if (!float.IsFinite(heights[end]) || IsSky(end)) continue;
                    var missing = current - previous - 1;
                    if (previous >= 0 && missing > 0 && missing <= levelWidth)
                    {
                        var first = start + previous * sampleStride;
                        var firstLevel = IsLevelSupport(first);
                        var lastLevel = IsLevelSupport(end);
                        if (firstLevel && lastLevel)
                            CollectRun(first, end, sampleStride, missing, step, GapKind.Level);
                        else if (missing <= seamWidth &&
                            (firstLevel && IsRaisedObstacle(end) || lastLevel && IsRaisedObstacle(first)))
                            CollectRun(first, end, sampleStride, missing, step, GapKind.Seam);
                    }
                    previous = current;
                }
            }
        }

        void CollectRun(int first, int last, int stride, int missing, double step, GapKind kind)
        {
            var isLevel = kind == GapKind.Level;
            var low = isLevel ? -shorterSpan * SupportEvidenceTolerance
                : Math.Min(heights[first], heights[last]) - shorterSpan * SeamToleranceBelow;
            var high = isLevel ? shorterSpan * SupportEvidenceTolerance
                : Math.Max(heights[first], heights[last]) + shorterSpan * SeamToleranceAbove;
            for (var index = first + stride; index < last; index += stride)
            {
                if (!float.IsNaN(heights[index]) || IsSky(index) || isLevel && outside[index]
                    || !(observed[index] >= low && observed[index] <= high))
                    return;
            }

            var distance = (missing + 1) * step;
            var weight = (float)(1 / (distance * distance));
            var change = (double)heights[last] - heights[first];
            for (var offset = 1; offset <= missing; offset++)
            {
                var index = first + offset * stride;
                var previous = candidates[index];
                if (!isLevel && previous.Kind == GapKind.Level) continue;
                // A level patch supported on both sides takes precedence over an inferred slope crossing it.
                if (previous.Kind != kind) previous = default;
                var t = offset / (missing + 1d);
                if (!isLevel) t *= t * (3 - 2 * t);
                var elevation = heights[first] + change * t;
                var combined = previous.Weight + weight;
                var blended = previous.Height + (elevation - previous.Height) * weight / combined;
                candidates[index] = new((float)blended, combined, kind);
            }
        }
    }
}
