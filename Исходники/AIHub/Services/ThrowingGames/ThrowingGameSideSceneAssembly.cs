using System.IO;
using System.Windows.Media.Media3D;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameSideGround(double X1, double Y1, double X2, double Y2)
{
    internal bool IsValid => X1 is >= 0 and <= 1 && Y1 is >= 0 and <= 1 && X2 is >= 0 and <= 1 && Y2 is >= 0 and <= 1
        && Math.Abs(X2 - X1) >= .05;

    internal double At(double u) => Y1 + (u - X1) * (Y2 - Y1) / (X2 - X1);

    internal bool IsOnOrBelow(double u, double v) =>
        u >= Math.Min(X1, X2) && u <= Math.Max(X1, X2) && v >= At(u);
}

internal sealed record ThrowingGameSideSceneAssembly(ThrowingGameSideCollisionData Data, byte[] Owners, byte[] Conflicts,
    int ConflictCount, byte[] Obstacles, ThrowingGameSideGround? Ground, double ForegroundDistance, double BackgroundDistance,
    bool UsesDepth)
{
    private const byte Foreground = 1;
    private const byte Middle = 2;
    private const byte Background = 3;
    private const int MinimumDepthSamples = 24;
    private const int MaximumDepthSamples = 10_000;

    internal ThrowingGameSideRepairs Repairs { get; init; } = new();

    internal double DepthInSceneWidths(double relativeDepth) =>
        relativeDepth * (relativeDepth >= 0 ? ForegroundDistance : BackgroundDistance);

    internal static ThrowingGameSideSceneAssembly Build(ThrowingGameSideCollisionData data, ThrowingGameTerrainResult? terrain,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (width, height) = (data.Width, data.Height);
        var size = width * height;
        if (!ThrowingGameSideCollisionData.ValidSize(width, height)
            || data.Foreground?.Length != size || data.Middle?.Length != size || data.Background?.Length != size
            || data.Settings is not { IsValid: true } || !data.ValidOverrides(token))
            throw new InvalidDataException("ThrowingGames.Collision.InvalidData");

        var depth = terrain is null ? null : ThrowingGameCollisionHeightmapArchive.TryReadSideDepth(terrain, token);
        var owners = new byte[size];
        var conflicts = new byte[size];
        var obstacles = new byte[size];
        var conflictCount = 0;
        var ground = data.Settings.Ground;
        List<float>[] planes = [[], [], [], []];
        var supportPoints = new List<Point3D>();
        var markedSupportPoints = new List<Point3D>();
        var markedFloorRows = data.FloorOverrides is null ? [] : Enumerable.Repeat(-1, width).ToArray();
        var sampleStep = ((size + MaximumDepthSamples - 1) / MaximumDepthSamples) | 1;
        for (var y = 0; y < height; y++)
        {
            token.ThrowIfCancellationRequested();
            var v = (y + .5) / height;
            for (var x = 0; x < width; x++)
            {
                var u = (x + .5) / width;
                var index = y * width + x;
                var front = data.Foreground[index] == 1;
                var middle = data.Middle[index] == 1;
                var back = data.Background[index] == 1;
                var owner = owners[index] = front ? Foreground : middle ? Middle : back ? Background : (byte)0;
                if ((front && (middle || back)) || (middle && back))
                {
                    conflicts[index] = 1;
                    conflictCount++;
                }

                var middleOwner = owner == Middle;
                var markedFloor = middleOwner && data.FloorOverrides?[index] == 1;
                var markedObstacle = middleOwner && data.ObstacleOverrides?[index] == 1;
                if (markedFloor && markedFloorRows[x] == -1) markedFloorRows[x] = y;
                if (markedObstacle || (middleOwner && !markedFloor && ground?.IsOnOrBelow(u, v) != true))
                    obstacles[index] = 1;
                if (depth is null) continue;

                var sampleIndex = depth.Index(u, v);
                var support = !markedObstacle && depth.IsSupport(sampleIndex);
                if (support && middleOwner) obstacles[index] = 0;
                if (index % sampleStep != 0 || depth.Values[sampleIndex] is not (> 0 and < float.PositiveInfinity)) continue;

                var z = depth.Values[sampleIndex];
                planes[owner].Add(z);
                if (markedFloor) markedSupportPoints.Add(depth.CameraPoint(u, v, z));
                if (support || markedFloor) supportPoints.Add(depth.CameraPoint(u, v, z));
            }
        }

        var frontDistance = data.Settings.ForegroundDistance;
        var backDistance = data.Settings.BackgroundDistance;
        var markedEdge = ground is null ? ThrowingGameSideGroundFit.FindMarkedEdge(markedFloorRows, height) : null;
        bool usesDepth = depth is not null && planes.Sum(samples => samples.Count) >= MinimumDepthSamples;
        if (usesDepth && depth is not null)
        {
            var middleDepth = Median(planes[Middle]);
            if (middleDepth is null && supportPoints.Count >= MinimumDepthSamples)
                middleDepth = supportPoints.OrderBy(point => point.Z).ElementAt(supportPoints.Count / 2).Z;

            if (middleDepth is double z)
            {
                var projectedWidth = z * (depth.CameraU(1) - depth.CameraU(0)) / depth.Fx;
                if (Median(planes[Foreground]) is double near && near < z)
                    frontDistance *= (z - near) / projectedWidth;
                if (Median(planes[Background]) is double far && far > z)
                    backDistance *= (far - z) / projectedWidth;
                ground ??= ThrowingGameSideGroundFit.Find(depth, markedSupportPoints, z, token)
                    ?? markedEdge
                    ?? ThrowingGameSideGroundFit.Find(depth, supportPoints, z, token);
            }
        }

        ground ??= markedEdge;
        return new(data, owners, conflicts, conflictCount, obstacles, ground, frontDistance, backDistance, usesDepth);
    }

    private static double? Median(List<float> samples)
    {
        if (samples.Count < MinimumDepthSamples) return null;
        samples.Sort();
        return samples[samples.Count / 2];
    }
}
