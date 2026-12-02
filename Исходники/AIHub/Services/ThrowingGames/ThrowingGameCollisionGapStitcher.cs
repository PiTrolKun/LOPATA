namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameCollisionGapStitcher
{
    private const double MaximumGapFraction = .02;
    private const double ReferenceHeightFactor = .25;
    private const double MaximumReferenceSlope = 1.5;
    private const double ReferenceHeightTolerance = .002;

    private readonly record struct Candidate(float Height, float Weight);

    internal static int Stitch(int width, int height, float[] heights, byte[]? sky,
        double spanX, double spanZ, CancellationToken token)
    {
        if (width < 3 || height < 3) return 0;

        var unavailable = 0;
        for (var row = 0; row < height; row++)
        {
            token.ThrowIfCancellationRequested();
            for (var index = row * width; index < (row + 1) * width; index++)
                if (!HasHeight(index)) unavailable++;
        }
        if (unavailable == 0 || unavailable == heights.Length) return 0;

        var excluded = new bool[heights.Length];
        var excludedCount = MarkOutside(width, height, heights, sky, excluded, token);
        if (excludedCount == unavailable) return 0;

        var candidates = new Candidate[heights.Length];
        var shorterSpan = Math.Min(spanX, spanZ);
        Collect(height, width, width, 1, spanX / shorterSpan / (width - 1));
        Collect(width, height, 1, width, spanZ / shorterSpan / (height - 1));

        // Publish only after both directions have used the original anchors.
        token.ThrowIfCancellationRequested();
        var stitched = 0;
        for (var index = 0; index < candidates.Length; index++)
        {
            if (candidates[index].Weight <= 0) continue;
            heights[index] = candidates[index].Height;
            stitched++;
        }
        return stitched;

        bool HasHeight(int index) => float.IsFinite(heights[index]) && (sky is null || sky[index] == 0);

        void Collect(int lines, int samples, int lineStride, int sampleStride, double step)
        {
            var maximumGap = Math.Max(1, (int)(MaximumGapFraction / step));
            for (var line = 0; line < lines; line++)
            {
                token.ThrowIfCancellationRequested();
                var start = line * lineStride;
                var previous = -1;
                for (var current = 0; current < samples; current++)
                {
                    var end = start + current * sampleStride;
                    if (!HasHeight(end)) continue;
                    var missing = current - previous - 1;
                    if (previous >= 0 && missing > 0 && missing <= maximumGap)
                        CollectRun(start + previous * sampleStride, end, sampleStride, missing, step);
                    previous = current;
                }
            }
        }

        void CollectRun(int first, int last, int stride, int missing, double step)
        {
            var change = (double)heights[last] - heights[first];
            var distance = (missing + 1) * step;
            // Measure the rim at a fixed low relief. The user's height slider never affects eligibility.
            if (Math.Abs(change) / shorterSpan * ReferenceHeightFactor > MaximumReferenceSlope * distance + ReferenceHeightTolerance)
                return;

            for (var index = first + stride; index < last; index += stride)
                if (excluded[index] || !float.IsNaN(heights[index])) return;

            var weight = (float)(1 / (distance * distance));
            for (var offset = 1; offset <= missing; offset++)
            {
                var index = first + offset * stride;
                var elevation = heights[first] + change * offset / (missing + 1);
                var previous = candidates[index];
                var combined = previous.Weight + weight;
                var blended = previous.Height + (elevation - previous.Height) * weight / combined;
                candidates[index] = new((float)blended, combined);
            }
        }
    }

    internal static int MarkOutside(int width, int height, float[] heights, byte[]? sky, bool[] excluded, CancellationToken token)
    {
        var queue = new int[heights.Length];
        var count = 0;
        var bottom = (height - 1) * width;
        for (var x = 0; x < width; x++)
        {
            Enqueue(x);
            Enqueue(bottom + x);
        }
        for (var y = 1; y < height - 1; y++)
        {
            Enqueue(y * width);
            Enqueue((y + 1) * width - 1);
        }
        if (sky is not null)
        {
            for (var row = 0; row < height; row++)
            {
                token.ThrowIfCancellationRequested();
                for (var index = row * width; index < (row + 1) * width; index++)
                    if (sky[index] != 0) Enqueue(index);
            }
        }

        for (var read = 0; read < count; read++)
        {
            if ((read & 4095) == 0) token.ThrowIfCancellationRequested();
            var index = queue[read];
            var y = index / width;
            var x = index - y * width;
            // A diagonal opening is still a connection to the outside or sky.
            for (var row = Math.Max(0, y - 1); row <= Math.Min(height - 1, y + 1); row++)
            for (var column = Math.Max(0, x - 1); column <= Math.Min(width - 1, x + 1); column++)
                Enqueue(row * width + column);
        }
        return count;

        void Enqueue(int index)
        {
            if (excluded[index] || (float.IsFinite(heights[index]) && (sky is null || sky[index] == 0))) return;
            excluded[index] = true;
            queue[count++] = index;
        }
    }
}
