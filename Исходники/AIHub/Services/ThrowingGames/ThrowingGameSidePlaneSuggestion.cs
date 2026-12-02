using System.IO;
using System.IO.Compression;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameSidePlaneSuggestion(int Width, int Height, byte[] Owners, double NearBoundary,
    double FarBoundary)
{
    private const int HistogramBins = 128;
    private const int MaximumQuantileSamples = 8192;

    internal static ThrowingGameSidePlaneSuggestion? Build(ThrowingGameSideCollisionData data,
        ThrowingGameTerrainResult terrain, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ThrowingGameSideCollisionData.ValidSize(data.Width, data.Height)
            || ThrowingGameCollisionHeightmapArchive.TryReadFullSideDistance(terrain, token) is not { } map
            || FindBoundaries(map.Values, token) is not { } boundaries)
            return null;

        var (near, far) = boundaries;
        var owners = new byte[data.Width * data.Height];
        for (var y = 0; y < data.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var sourceY = (int)((y + .5) * map.Height / data.Height);
            for (var x = 0; x < data.Width; x++)
            {
                var sourceX = (int)((x + .5) * map.Width / data.Width);
                var distance = map.Values[sourceY * map.Width + sourceX];
                if (!Valid(distance)) continue;
                owners[y * data.Width + x] = distance <= near ? (byte)1 : distance <= far ? (byte)2 : (byte)3;
            }
        }

        return new(data.Width, data.Height, owners, near, far);
    }

    private static (double Near, double Far)? FindBoundaries(float[] values, CancellationToken token)
    {
        var sample = new float[Math.Min(values.Length, MaximumQuantileSamples)];
        var validCount = 0;
        var random = new Random(32);
        for (var pixel = 0; pixel < values.Length; pixel++)
        {
            if ((pixel & 4095) == 0) token.ThrowIfCancellationRequested();
            var distance = values[pixel];
            if (!Valid(distance)) continue;
            var slot = validCount < sample.Length ? validCount : random.Next(validCount + 1);
            if (slot < sample.Length) sample[slot] = distance;
            validCount++;
        }

        if (validCount < Math.Max(24, values.Length / 100)) return null;
        var sampleCount = Math.Min(validCount, sample.Length);
        Array.Sort(sample, 0, sampleCount);
        var lower = Math.Log(sample[(int)(.02 * (sampleCount - 1))]);
        var upper = Math.Log(sample[(int)(.98 * (sampleCount - 1))]);
        if (upper - lower < Math.Log(1.05)) return null;

        // Logarithmic distance compares relative separations. Bound the influence of occasional depth outliers.
        var step = (upper - lower) / HistogramBins;
        var counts = new int[HistogramBins];
        for (var pixel = 0; pixel < values.Length; pixel++)
        {
            if ((pixel & 4095) == 0) token.ThrowIfCancellationRequested();
            if (!Valid(values[pixel])) continue;
            var bin = (int)((Math.Log(values[pixel]) - lower) / step);
            counts[Math.Clamp(bin, 0, HistogramBins - 1)]++;
        }

        var cumulative = new int[HistogramBins + 1];
        var weighted = new double[HistogramBins + 1];
        for (var bin = 0; bin < HistogramBins; bin++)
        {
            cumulative[bin + 1] = cumulative[bin] + counts[bin];
            weighted[bin + 1] = weighted[bin] + (bin + .5) * counts[bin];
        }

        var minimumGroup = Math.Max(6, (int)Math.Ceiling(.025 * validCount));
        var minimumGap = Math.Log(1.025) / step;
        var best = double.NegativeInfinity;
        var (bestNear, bestFar) = (0, 0);
        for (var near = 1; near < HistogramBins - 1; near++)
        {
            token.ThrowIfCancellationRequested();
            var firstCount = cumulative[near];
            if (firstCount < minimumGroup) continue;
            var firstMean = weighted[near] / firstCount;
            for (var far = near + 1; far < HistogramBins; far++)
            {
                var middleCount = cumulative[far] - firstCount;
                var lastCount = validCount - cumulative[far];
                if (middleCount < minimumGroup || lastCount < minimumGroup) continue;

                var middleMean = (weighted[far] - weighted[near]) / middleCount;
                var lastMean = (weighted[^1] - weighted[far]) / lastCount;
                if (middleMean - firstMean < minimumGap || lastMean - middleMean < minimumGap) continue;
                // Maximizing the between-group variance minimizes variance of distances inside each plan.
                var score = firstCount * firstMean * firstMean + middleCount * middleMean * middleMean
                    + lastCount * lastMean * lastMean;
                if (score <= best) continue;
                (best, bestNear, bestFar) = (score, near, far);
            }
        }

        return bestNear == 0 ? null : (Boundary(bestNear), Boundary(bestFar));

        double Boundary(int cut)
        {
            var left = cut - 1;
            var right = cut;
            while (counts[left] == 0) left--;
            while (counts[right] == 0) right++;
            return Math.Exp(lower + (left + right + 1) * .5 * step);
        }
    }

    private static bool Valid(float distance) => distance is > 0 and < float.PositiveInfinity;
}

internal static partial class ThrowingGameCollisionHeightmapArchive
{
    internal static (int Width, int Height, float[] Values)? TryReadFullSideDistance(ThrowingGameTerrainResult terrain,
        CancellationToken token)
    {
        if (terrain.Camera.View != ThrowingGamePerspective.Side) return null;

        try
        {
            var path = ThrowingGameCollisionMesh.ArchivePath(terrain);
            SafeUpdatePath.RejectLinks(path);
            using var file = File.OpenRead(path);
            if (file.Length > 128L * 1024 * 1024) return null;
            using var archive = new ZipArchive(file, ZipArchiveMode.Read);
            if (archive.GetEntry("distance.npy") is null) return null;

            var source = ReadIntegers(archive, "source_size.npy", 2);
            var original = ReadIntegers(archive, "native_crop.npy", 4);
            var model = ReadIntegers(archive, "model_size.npy", 2);
            var crop = ReadIntegers(archive, "model_crop.npy", 4);
            var summary = terrain.Summary;
            if (summary.SourceWidth != source[0] || summary.SourceHeight != source[1]
                || summary.Width != source[0] || summary.Height != source[1]
                || source.Any(side => side < 2) || model.Any(side => side is < 2 or > MaxSide)
                || !IsFullCrop(summary.Crop, source) || !IsFullCrop(original, source) || !IsFullCrop(crop, model))
                return null;

            return (model[0], model[1], ReadHeights(archive, model[0], model[1], token, "distance.npy"));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }

        static bool IsFullCrop(int[] crop, int[] size) =>
            crop is [0, 0, var width, var height] && width == size[0] && height == size[1];
    }
}
