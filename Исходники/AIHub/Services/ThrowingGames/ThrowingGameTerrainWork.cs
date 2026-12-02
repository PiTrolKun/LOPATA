using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using AIHub.Models;
using AIHub.Services.ImageLayers;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameTerrainCamera(ThrowingGamePerspective View, double? Elevation,
    bool FromAi = false, double Horizontal = 0, double Vertical = 0);

internal sealed record ThrowingGameTerrainScale(double X1, double Y1, double X2, double Y2, double Meters);

internal sealed record ThrowingGameTerrainTrial(double Apex, bool Contact, double? Clearance, double? FirstContact);

internal sealed record ThrowingGameTerrainSummary(int Width, int Height, int SourceWidth, int SourceHeight, int[] Crop,
    bool Metric, double?[] Profile, double?[] DistanceProfile, double? Length, double ContourInterval, double SkyFraction,
    ThrowingGameTerrainTrial[] Outcomes, double? EstimatedElevation, double? ProbeRadius, bool SamUsed, bool FlorenceUsed);

internal sealed record ThrowingGameTerrainResult(string ProjectId, string SourcePath, ThrowingGameLayout Layout,
    ThrowingGameTerrainCamera Camera, ThrowingGameTerrainScale? Scale, string HeightPath, string DistancePath,
    ThrowingGameTerrainSummary Summary, string? OperationId);

internal sealed class ThrowingGameTerrainWork
{
    internal const string BackgroundKind = "throwing_games.terrain";
    private const int Recipe = 1;
    private const string ReceiptName = "terrain.json";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter<ThrowingGamePerspective>(JsonNamingPolicy.CamelCase, false) }
    };

    private sealed record Scene(string ProjectId, string SourceHash, ThrowingGameLayout Layout, ThrowingGameTerrainCamera Camera,
        int RecipeVersion);
    private sealed record Job(string Id, string SourcePath, Scene Scene, ThrowingGameTerrainScale? Scale);
    private sealed record Receipt(Scene Scene, ThrowingGameTerrainScale? Scale, string OperationId,
        ThrowingGameTerrainSummary Summary, OutputProvenance Provenance);

    private readonly Lazy<ThrowingGameTerrainRuntime> _runtime = new(() => new(new(), new StorageSettingsStore().LoadOrCreate(),
        new AppSettingsStore().LoadOrCreate().ModelDownloads?.MaximumParallelConnections ?? 0));

    internal Task<bool> PrepareAsync(bool download, CancellationToken token) => PrepareAsync(download, null, token);

    internal Task<bool> PrepareAsync(bool download, IProgress<ManagedModelDownloadProgress>? progress, CancellationToken token) =>
        _runtime.Value.PrepareAsync(download, progress, token);

    internal async Task<ThrowingGameTerrainResult> GenerateAsync(string projectId, string sourcePath,
        ThrowingGameLayout layout, ThrowingGameTerrainCamera camera, ThrowingGameTerrainScale? scale, CancellationToken token,
        string? title = null)
    {
        using var source = OpenSource(sourcePath);
        var scene = await IdentifyAsync(projectId, source, layout, camera, token);
        var job = new Job(Guid.NewGuid().ToString("N"), source.Name, scene, scale);
        ValidateJob(job);
        var background = new BackgroundOperationState
        {
            Id = job.Id, Kind = BackgroundKind, Title = title ?? "Карта рельефа", Project = projectId,
            Input = JsonSerializer.SerializeToElement(job, Json)
        };
        return await RunAsync(job, background, token);
    }

    internal Task RestoreAsync(BackgroundOperationState state, CancellationToken token) =>
        RunAsync(ReadJob(state), state, token);

    internal static ThrowingGameTerrainResult? TryGetResult(BackgroundOperationState state)
    {
        if (state.Phase != BackgroundOperationPhase.Completed || state.Kind != BackgroundKind) return null;
        try
        {
            var job = ReadJob(state);
            return ReadResult(job.SourcePath, job.Scene, ResultDirectory(job.Scene, job.Scale));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or ArgumentException or InvalidOperationException)
        { return null; }
    }

    internal async Task<ThrowingGameTerrainResult?> FindAsync(string projectId, string sourcePath, ThrowingGameLayout layout,
        ThrowingGameTerrainCamera camera, ThrowingGameTerrainScale? scale, CancellationToken token)
    {
        using var source = OpenSource(sourcePath);
        var scene = await IdentifyAsync(projectId, source, layout, camera, token);
        return ReadResult(source.Name, scene, ResultDirectory(scene, scale));
    }

    internal async Task<ThrowingGameTerrainResult?> FindLatestAsync(string projectId, string sourcePath, ThrowingGameLayout layout,
        ThrowingGameTerrainCamera camera, CancellationToken token)
    {
        using var source = OpenSource(sourcePath);
        var scene = await IdentifyAsync(projectId, source, layout, camera, token);
        return FindLatestResult(source.Name, scene, SavedDirectories(SceneDirectory(scene)), token);
    }

    internal async Task<ThrowingGameTerrainResult?> FindSideGeometryAsync(string projectId, string sourcePath,
        ThrowingGameLayout layout, ThrowingGameTerrainCamera camera, CancellationToken token)
    {
        if (camera.View != ThrowingGamePerspective.Side) return null;
        using var source = OpenSource(sourcePath);
        var scene = await IdentifyAsync(projectId, source, layout, camera, token);
        return await Task.Run(() =>
        {
            var exactDirectory = SceneDirectory(scene);
            return FindLatestResult(source.Name, scene, SavedDirectories(exactDirectory), token)
                // The image-space depth and support do not depend on the aiming markers.
                ?? FindLatestResult(source.Name, scene, SavedDirectories(Path.GetDirectoryName(exactDirectory)!)
                    .Where(directory => directory != exactDirectory).SelectMany(SavedDirectories), token, useSideGeometry: true);
        }, token);
    }

    internal static ThrowingGameTerrainResult CopyExportTerrain(ThrowingGameTerrainResult terrain,
        ThrowingGameCollisionScene scene, byte[]? acceptedMask, CancellationToken token)
    {
        var folder = Path.GetDirectoryName(terrain.HeightPath)!;
        var receipt = ReadJson<Receipt>(Path.Combine(folder, ReceiptName));
        var exportedScene = receipt.Scene with { SourceHash = scene.SourceHash };
        var destination = ResultDirectory(exportedScene, terrain.Scale);
        Directory.CreateDirectory(destination);
        var height = Path.Combine(destination, "height.png");
        var distance = Path.Combine(destination, "distance.png");
        ThrowingGameExportImage.Copy(terrain.HeightPath, height, token);
        ThrowingGameExportImage.Copy(terrain.DistancePath, distance, token);
        var geometry = ThrowingGameCollisionMesh.ArchivePath(terrain);
        if (File.Exists(geometry))
            ThrowingGameExportImage.Copy(geometry, Path.Combine(destination, "geometry.npz"), token);
        if (acceptedMask is not null)
            File.WriteAllBytes(Path.Combine(destination, ThrowingGameCollisionHeightmapArchive.ExportedMaskName), acceptedMask);
        var sanitized = receipt with
        {
            Scene = exportedScene,
            Provenance = receipt.Provenance with { Author = null }
        };
        File.WriteAllText(Path.Combine(destination, ReceiptName), JsonSerializer.Serialize(sanitized, Json));
        return terrain with { SourcePath = scene.SourcePath, HeightPath = height, DistancePath = distance };
    }

    internal static void RebaseExampleTerrain(string root, string sourceId, string projectId)
    {
        if (!Directory.Exists(root)) return;
        foreach (var sceneDirectory in SavedDirectories(root).ToArray())
        {
            foreach (var resultDirectory in SavedDirectories(sceneDirectory))
            {
                var path = Path.Combine(resultDirectory, ReceiptName);
                var receipt = ReadJson<Receipt>(path);
                if (receipt.Scene.ProjectId != sourceId || Key(receipt.Scene) != Path.GetFileName(sceneDirectory))
                    throw new InvalidDataException("Invalid example terrain identity.");
                var scene = receipt.Scene with { ProjectId = projectId };
                var destination = Path.Combine(root, Key(scene), Path.GetFileName(resultDirectory));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.WriteAllText(path, JsonSerializer.Serialize(receipt with { Scene = scene }, Json));
                Directory.Move(resultDirectory, destination);
            }
            Directory.Delete(sceneDirectory);
        }
    }

    private static IEnumerable<string> SavedDirectories(string root) => Directory.Exists(root)
        ? Directory.EnumerateDirectories(root).Where(path => IsHex(Path.GetFileName(path), 64))
        : [];

    private static ThrowingGameTerrainResult? FindLatestResult(string source, Scene scene, IEnumerable<string> directories,
        CancellationToken token, bool useSideGeometry = false) => directories.Select(directory =>
    {
        token.ThrowIfCancellationRequested();
        return ReadResult(source, scene, directory, useSideGeometry);
    }).OfType<ThrowingGameTerrainResult>().MaxBy(result =>
        File.GetLastWriteTimeUtc(Path.Combine(Path.GetDirectoryName(result.HeightPath)!, ReceiptName)));

    private Task<ThrowingGameTerrainResult> RunAsync(Job job, BackgroundOperationState background, CancellationToken token) =>
        ApplicationBackgroundOperations.RunAsync(BackgroundKind, background.Title, job.Scene.ProjectId, job,
            attempt => ExecuteAsync(job, attempt), token, background);

    private async Task<ThrowingGameTerrainResult> ExecuteAsync(Job job, CancellationToken token)
    {
        using var source = OpenSource(job.SourcePath);
        if (await HashAsync(source, token) != job.Scene.SourceHash)
            throw new BackgroundOperationFailedException("ThrowingGames.Terrain.SourceChanged");
        var destination = ResultDirectory(job.Scene, job.Scale);
        if (ReadResult(source.Name, job.Scene, destination) is { } cached)
            return cached with { OperationId = job.Id };

        var stage = Path.Combine(SceneDirectory(job.Scene), ".pending-" + job.Id);
        SafeUpdatePath.RejectLinks(stage);
        if (!File.Exists(Path.Combine(stage, ReceiptName)))
        {
            await ApplicationBackgroundOperations.RetireModelsAsync();
            Directory.CreateDirectory(stage);
            var request = Path.Combine(stage, "request.json");
            SafeUpdatePath.RejectLinks(request);
            await File.WriteAllBytesAsync(request, JsonSerializer.SerializeToUtf8Bytes(new
            {
                sourcePath = source.Name, job.Scene.Layout, job.Scene.Camera, job.Scale
            }, Json), token);
            try { await _runtime.Value.RunAsync(request, stage, token); }
            finally { File.Delete(request); }
            await RecordResultAsync(stage, job, token);
            ApplicationBackgroundOperations.Current?.SaveCheckpoint(new { rendered = true, recipe = Recipe });
        }

        var result = ReadResult(source.Name, job.Scene, stage)
            ?? throw new BackgroundOperationFailedException("ThrowingGames.Terrain.InvalidResult");
        token.ThrowIfCancellationRequested();
        if (Directory.Exists(destination))
        {
            if (ReadResult(source.Name, job.Scene, destination) is { } existing)
                return existing with { OperationId = job.Id };
            // Preserve a damaged result for inspection and allow a fresh analysis of the same scene.
            Directory.Move(destination, destination + ".invalid-" + job.Id);
        }
        Directory.Move(stage, destination);
        return result with { HeightPath = Path.Combine(destination, "height.png"), DistancePath = Path.Combine(destination, "distance.png") };
    }

    private static async Task RecordResultAsync(string stage, Job job, CancellationToken token)
    {
        var report = Path.Combine(stage, "result.json");
        var summary = ReadJson<ThrowingGameTerrainSummary>(report);
        ValidateSummary(summary, job.Scale);
        var now = DateTimeOffset.UtcNow;
        var models = ThrowingGameTerrainRuntime.ModelUses.ToList();
        if (summary.FlorenceUsed) models.Add(LayerToolWorker.Florence);
        if (summary.SamUsed) models.Add(LayerSamBatch.Model);
        var provenance = new OutputProvenance
        {
            Scenario = "throwing-games/terrain", CreatedUtc = now, ExportedUtc = now,
            ModelHistory = "recorded-version", Models = models.ToArray()
        };
        var fields = new Dictionary<string, string> { ["LOPATA.Provenance"] = provenance.Json(), ["XML:com.adobe.xmp"] = provenance.Xmp() };
        foreach (var name in new[] { "height.png", "distance.png" })
        {
            var png = Path.Combine(stage, name);
            ValidatePng(png, summary);
            PngMetadataWriter.Write(png, fields, token);
        }

        var pending = Path.Combine(stage, "terrain.tmp.json");
        SafeUpdatePath.RejectLinks(pending);
        await File.WriteAllBytesAsync(pending, JsonSerializer.SerializeToUtf8Bytes(
            new Receipt(job.Scene, job.Scale, job.Id, summary, provenance), Json), token);
        File.Move(pending, Path.Combine(stage, ReceiptName));
    }

    private static ThrowingGameTerrainResult? ReadResult(string source, Scene scene, string directory, bool useSideGeometry = false)
    {
        try
        {
            var receiptPath = Path.Combine(directory, ReceiptName);
            SafeUpdatePath.RejectLinks(receiptPath);
            if (!File.Exists(receiptPath)) return null;
            var receipt = ReadJson<Receipt>(receiptPath);
            if (!IsHex(receipt.OperationId, 32) || receipt.Scene is not { Layout: { } storedLayout } stored) return null;
            if (stored != scene)
            {
                if (!useSideGeometry || stored with { Layout = scene.Layout } != scene
                    || (storedLayout.ViewX, storedLayout.ViewY, storedLayout.ViewWidth, storedLayout.ViewHeight)
                        != (scene.Layout.ViewX, scene.Layout.ViewY, scene.Layout.ViewWidth, scene.Layout.ViewHeight)
                    || Path.GetFileName(Path.GetDirectoryName(directory)) != Key(stored)
                    || !File.Exists(Path.Combine(directory, "geometry.npz"))) return null;
            }
            var name = Path.GetFileName(directory);
            if (name != Key(receipt.Scale) && name != ".pending-" + receipt.OperationId) return null;
            ValidateSummary(receipt.Summary, receipt.Scale);
            var height = Path.Combine(directory, "height.png");
            var distance = Path.Combine(directory, "distance.png");
            ValidatePng(height, receipt.Summary);
            ValidatePng(distance, receipt.Summary);
            return new(stored.ProjectId, source, stored.Layout, stored.Camera, receipt.Scale,
                height, distance, receipt.Summary, receipt.OperationId);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException)
        { return null; }
    }

    private static void ValidateSummary(ThrowingGameTerrainSummary value, ThrowingGameTerrainScale? scale)
    {
        if (value.Crop is not [var x, var y, var w, var h] || value.Width != w || value.Height != h
            || w <= 0 || h <= 0 || x < 0 || y < 0 || x + (long)w > value.SourceWidth || y + (long)h > value.SourceHeight
            || value.Metric && scale is null || value.Profile is not { Length: >= 2 and <= 1024 }
            || value.DistanceProfile?.Length != value.Profile.Length || value.SkyFraction is < 0 or > 1
            || !double.IsFinite(value.ContourInterval) || value.ContourInterval <= 0
            || value.Outcomes is null || value.Outcomes.Length != (value.ProbeRadius is > 0 ? 2 : 0)
            || value.Outcomes.Length > 0 && value.Length is not > 0
            || value.Outcomes.Any(trial => trial is null || trial.Apex <= 0 || trial.FirstContact is < 0 or > 1))
            throw new InvalidDataException("ThrowingGames.Terrain.InvalidResult");
    }

    private static void ValidatePng(string path, ThrowingGameTerrainSummary summary)
    {
        SafeUpdatePath.RejectLinks(path);
        using var stream = File.OpenRead(path);
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || !header[12..16].SequenceEqual("IHDR"u8)
            || System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[16..20]) != summary.Width
            || System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(header[20..24]) != summary.Height)
            throw new InvalidDataException("ThrowingGames.Terrain.InvalidResult");
    }

    private static T ReadJson<T>(string path) where T : class
    {
        SafeUpdatePath.RejectLinks(path);
        using var input = File.OpenRead(path);
        if (input.Length > 128 * 1024) throw new InvalidDataException("ThrowingGames.Terrain.InvalidResult");
        return JsonSerializer.Deserialize<T>(input, Json)
            ?? throw new InvalidDataException("ThrowingGames.Terrain.InvalidResult");
    }

    private static FileStream OpenSource(string path)
    {
        SafeUpdatePath.RejectLinks(path);
        return new FileStream(Path.GetFullPath(path), FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
    }

    private static async Task<Scene> IdentifyAsync(string projectId, FileStream source, ThrowingGameLayout layout,
        ThrowingGameTerrainCamera camera, CancellationToken token) =>
        new(projectId, await HashAsync(source, token), layout, camera, Recipe);

    private static async Task<string> HashAsync(Stream source, CancellationToken token) =>
        Convert.ToHexStringLower(await SHA256.HashDataAsync(source, token));

    private static string Key<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json)));
    private static string SceneDirectory(Scene scene) => Path.Combine(new ThrowingGameProjects().TerrainDirectory(scene.ProjectId), Key(scene));
    private static string ResultDirectory(Scene scene, ThrowingGameTerrainScale? scale) => Path.Combine(SceneDirectory(scene), Key(scale));
    private static bool IsHex(string? value, int length) => value is not null && value.Length == length
        && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static Job ReadJob(BackgroundOperationState state)
    {
        var job = state.Input.Deserialize<Job>(Json) ?? throw new InvalidDataException("ThrowingGames.Terrain.InvalidResult");
        ValidateJob(job);
        if (job.Id != state.Id || job.Scene.ProjectId != state.Project) throw new InvalidDataException("ThrowingGames.Terrain.InvalidResult");
        return job;
    }

    private static void ValidateJob(Job job)
    {
        if (!IsHex(job.Id, 32) || job.Scene is null || !IsHex(job.Scene.ProjectId, 32) || !IsHex(job.Scene.SourceHash, 64)
            || !Path.IsPathFullyQualified(job.SourcePath) || job.Scene.RecipeVersion != Recipe
            || job.Scene.Layout is null || !ThrowingGameProjects.ValidateTerrainLayout(job.Scene.Layout) || job.Scene.Camera is null
            || job.Scene.Camera.View is not (ThrowingGamePerspective.Top or ThrowingGamePerspective.Side)
            || job.Scene.Camera.Elevation is < 0 or > 90 || !double.IsFinite(job.Scene.Camera.Horizontal)
            || !double.IsFinite(job.Scene.Camera.Vertical)
            || job.Scale is { } scale && (!Point(scale.X1) || !Point(scale.Y1) || !Point(scale.X2) || !Point(scale.Y2)
                || scale.Meters is not (> 0 and <= 10_000) || (scale.X1 == scale.X2 && scale.Y1 == scale.Y2)))
            throw new InvalidDataException("ThrowingGames.Terrain.InvalidResult");

        static bool Point(double value) => value is >= 0 and <= 1;
    }
}
