using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VisualScenario;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal enum ThrowingGameExpansionDirection { Left, Right, Up, Down }

internal readonly record struct ThrowingGameExpansionBounds(int Width, int Height, int WorldX, int WorldY);

internal sealed record ThrowingGameExpansionPreview(Int32Rect Region, BitmapSource Bitmap, bool IsFinal = false);

internal sealed record ThrowingGameExpansionResult(string ProjectId, string SourcePath, string WorldPath,
    ThrowingGameExpansionDirection Direction, string Path);

internal sealed class ThrowingGameExpansion(VisualComponents components)
{
    internal string ImageModelId { get; set; } = VisualComponents.Turbo;
    internal const string BackgroundKind = "throwing_games.world_expansion";
    internal const int MaxWishesLength = ImageGenerationCatalog.PromptLengthLimit - 1024;
    private const string Family = "ThrowingGames/WorldExpansion";
    private const string Scenario = "throwing-games/world-expansion";
    private const string ResultName = "world.png";
    private const int BytesPerPixel = 4;
    private const uint Placeholder = 0xFF808080;
    private const int LegacyRecipe = 0;
    private const int CurrentRecipe = 1;
    private const int PreviewMaximumSide = 1024;

    private sealed record Job(string Id, string ProjectId, string SourcePath, string WorldPath, string SourceHash,
        string WorldHash, ThrowingGameExpansionDirection Direction, int Percent, string EngineSetId, int Seed,
        DateTimeOffset SubmittedAt, int RecipeVersion = LegacyRecipe, string? Wishes = null)
    {
        public string ImageModelId { get; init; } = VisualComponents.Turbo;
    }
    private sealed record Checkpoint(string Components, int Completed, int Total);
    internal sealed record Tile(Int32Rect Input, Int32Rect Context, Int32Rect Target, Int32Rect? JoinedEdge);
    internal sealed record Layout(int Width, int Height, int WorldX, int WorldY, Tile[] Tiles);

    private sealed class TilePreview(Tile tile, IProgress<ThrowingGameExpansionPreview> output, CancellationToken token)
        : IProgress<BitmapSource>
    {
        public void Report(BitmapSource frame)
        {
            if (token.IsCancellationRequested) return;
            var patch = ProjectPreview(tile, frame);
            if (!token.IsCancellationRequested) output.Report(patch);
        }
    }

    internal Task<bool> PrepareAsync(bool download, CancellationToken token) => PrepareAsync(download, null, token);

    internal async Task<bool> PrepareAsync(bool download, IProgress<ManagedModelDownloadProgress>? progress,
        CancellationToken token) =>
        await components.PrepareArtistAsync(ThrowingGameProjects.ImageModel(ImageModelId).Id, images: true, download, progress, token) is not null;

    internal ThrowingGamePerspectiveWork CreatePerspectiveWork() => new(components) { ImageModelId = ImageModelId };

    internal ThrowingGameProjectileTextureWork CreateProjectileTextureWork() => new(components) { ImageModelId = ImageModelId };

    internal ThrowingGameRoundTargetImageWork CreateRoundTargetImageWork() => new(components) { ImageModelId = ImageModelId };
    internal ThrowingGameRoundTargetImageWork CreatePartTextureWork() => new(components, partTexture: true) { ImageModelId = ImageModelId };
    internal ThrowingGameSideRepairWork CreateSideRepairWork() => new(components) { ImageModelId = ImageModelId };

    internal async Task<string> ExpandAsync(string projectId, string sourcePath, string worldPath,
        ThrowingGameExpansionDirection direction, int percent, CancellationToken token,
        IProgress<ThrowingGameExpansionPreview>? preview = null, string? wishes = null)
    {
        Validate(projectId, direction, percent);
        wishes = string.IsNullOrWhiteSpace(wishes) ? null : wishes.Trim();
        if (wishes?.Length > MaxWishesLength)
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        sourcePath = Path.GetFullPath(sourcePath);
        worldPath = Path.GetFullPath(worldPath);
        var sourceHash = await HashAsync(sourcePath, token);
        var worldHash = SamePath(sourcePath, worldPath) ? sourceHash : await HashAsync(worldPath, token);
        var job = new Job(Guid.NewGuid().ToString("N"), projectId, sourcePath, worldPath, sourceHash, worldHash,
            direction, percent, EngineSetSelection.ActiveId, RandomNumberGenerator.GetInt32(int.MaxValue), DateTimeOffset.UtcNow,
            CurrentRecipe, wishes) { ImageModelId = ImageModelId };
        var state = new BackgroundOperationState
        {
            Id = job.Id, Kind = BackgroundKind, Title = "Дорисовка мира", Project = job.ProjectId,
            Input = JsonSerializer.SerializeToElement(job)
        };
        return await RunAsync(job, state, token, preview);
    }

    internal async Task RestoreAsync(BackgroundOperationState state, CancellationToken token) =>
        await RunAsync(ReadJob(state), state, token);

    internal static ThrowingGameExpansionResult? TryGetResult(BackgroundOperationState state)
    {
        if (state.Kind != BackgroundKind || state.Phase != BackgroundOperationPhase.Completed) return null;
        try
        {
            var job = ReadJob(state);
            var path = Path.Combine(Workspace(job.Id), ResultName);
            SafeUpdatePath.RejectLinks(path);
            return File.Exists(path) ? new(job.ProjectId, job.SourcePath, job.WorldPath, job.Direction, path) : null;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException
            or ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    private Task<string> RunAsync(Job job, BackgroundOperationState state, CancellationToken token,
        IProgress<ThrowingGameExpansionPreview>? preview = null)
    {
        var checkpoint = state.Checkpoint?.Deserialize<Checkpoint>();
        return ApplicationBackgroundOperations.RunAsync(BackgroundKind, state.Title, state.Project, job, attempt =>
            ExecuteAsync(job, checkpoint, next =>
            {
                checkpoint = next;
                ApplicationBackgroundOperations.Current?.SaveCheckpoint(next);
            }, attempt, preview), token, state);
    }

    private async Task<string> ExecuteAsync(Job job, Checkpoint? checkpoint, Action<Checkpoint> save,
        CancellationToken token, IProgress<ThrowingGameExpansionPreview>? preview)
    {
        if (job.EngineSetId != EngineSetSelection.ActiveId)
            throw new BackgroundOperationWaitingException("Generation.Qwen.EngineSetRequired");

        var world = await ReadVerifiedAsync(job.WorldPath, job.WorldHash, token);
        var source = SamePath(job.SourcePath, job.WorldPath) ? world
            : await ReadVerifiedAsync(job.SourcePath, job.SourceHash, token);
        var model = ThrowingGameProjects.ImageModel(job.ImageModelId);
        var layout = Plan(source, world, job.Direction, job.Percent, model.MaximumSide, job.RecipeVersion);
        var cards = await components.PrepareArtistAsync(model.Id, images: true, download: false, null, token)
            ?? throw new BackgroundOperationWaitingException("Generation.DownloadRequired");
        var identity = ComponentIdentity(cards);
        if (checkpoint is not null && (checkpoint.Components != identity || checkpoint.Total != layout.Tiles.Length))
            throw new BackgroundOperationFailedException("ProfessionalImages.ResumeComponentsChanged");
        save(new(identity, checkpoint?.Completed ?? 0, layout.Tiles.Length));

        var directory = Workspace(job.Id);
        var runtimeFolder = Path.Combine(directory, "runtime");
        SafeUpdatePath.RejectLinks(runtimeFolder);
        ImageGenerationSessionStore.EnsureInitialized(runtimeFolder, job.Id);
        await ApplicationBackgroundOperations.RetireModelsExceptAsync(null);
        var raster = await Task.Run(() => BeginRaster(world, layout), token);
        await using var resident = IdeogramSession.Supports(model.Id) ? new ImageGenerationResident() : null;
        var models = new HashSet<OutputModelUse>();
        var revision = VisualComponents.ArtistRevision(model.Id, cards);
        for (var index = 0; index < layout.Tiles.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            var tile = layout.Tiles[index];
            var id = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
                FormattableString.Invariant($"{job.Id}/{index}"))).AsSpan(0, 16));
            var reference = Path.Combine(runtimeFolder, id + ".reference.png");
            var (width, height) = ProfessionalImageExecutor.Fit(model.Id, tile.Input.Width, tile.Input.Height);
            await Task.Run(() => MakeReference(reference, tile, raster, layout.Width, width, height, token), token);

            var request = new ImageGenerationRequest(id, model.Id, Prompt(tile, job.Direction, job.RecipeVersion, job.Wishes), width, height,
                [((long)job.Seed + index) % int.MaxValue], components.Root, runtimeFolder)
            {
                EngineSetId = job.EngineSetId, SubmittedAt = job.SubmittedAt, ReferenceImages = [reference]
            };
            // The native worker awaits its watcher before returning. The last callback for this region can then be the completed patch.
            var runtime = new ImageGenerationRuntime(new ImageGenerationNativeWorker(
                preview is null ? null : new TilePreview(tile, preview, token), resident));
            var turn = await runtime.RunAsync(request, cards, null, token, recordBackgroundCheckpoint: false);
            var result = turn.Results.Single();
            if (result.ProcessingError is { } error) throw new BackgroundOperationFailedException(error);
            var receipt = result.Runtime ?? throw new BackgroundOperationFailedException("Generation.InvalidImage");
            models.Add(new(model.Id, model.Name, receipt.ArtistRevision ?? revision ?? "", Scenario));
            var generated = ImageGenerationSessionStore.ResultPath(request, result.Index);
            await Task.Run(() => PasteGenerated(generated, tile, raster, layout.Width, token, preview), token);
            save(new(identity, Math.Max(index + 1, checkpoint?.Completed ?? 0), layout.Tiles.Length));
        }

        var destination = Path.Combine(directory, ResultName);
        var facts = new OutputProvenance
        {
            Scenario = Scenario, CreatedUtc = job.SubmittedAt, Models = models.ToArray(),
            ModelHistory = "recorded-expansion; earlier-source-history-unknown"
        };
        await Task.Run(() => WritePng(destination, CreateBitmap(raster, layout.Width, layout.Height), facts, token), token);
        return destination;
    }

    internal static ThrowingGameExpansionBounds GetBounds(int sourceWidth, int sourceHeight, int worldWidth, int worldHeight,
        ThrowingGameExpansionDirection direction, int percent)
    {
        if (sourceWidth < 1 || sourceHeight < 1 || worldWidth < sourceWidth || worldHeight < sourceHeight
            || !Enum.IsDefined(direction) || percent is < 1 or > 500)
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        var horizontal = direction is ThrowingGameExpansionDirection.Left or ThrowingGameExpansionDirection.Right;
        var sourceAxis = horizontal ? sourceWidth : sourceHeight;
        var extra = Math.Max(1, (sourceAxis * (long)percent + 50) / 100);
        var width = worldWidth + (horizontal ? extra : 0);
        var height = worldHeight + (horizontal ? 0 : extra);
        if (!ProfessionalImageCanvas.SupportedSize(width, height))
            throw new BackgroundOperationFailedException("Generation.InvalidInput");
        return new((int)width, (int)height, direction == ThrowingGameExpansionDirection.Left ? (int)extra : 0,
            direction == ThrowingGameExpansionDirection.Up ? (int)extra : 0);
    }

    internal static Layout Plan(BitmapSource source, BitmapSource world, ThrowingGameExpansionDirection direction,
        int percent, int maximumSide, int recipeVersion = CurrentRecipe)
    {
        var horizontal = direction is ThrowingGameExpansionDirection.Left or ThrowingGameExpansionDirection.Right;
        var before = direction is ThrowingGameExpansionDirection.Left or ThrowingGameExpansionDirection.Up;
        var sourceAxis = horizontal ? source.PixelWidth : source.PixelHeight;
        var sourceCross = horizontal ? source.PixelHeight : source.PixelWidth;
        var worldAxis = horizontal ? world.PixelWidth : world.PixelHeight;
        var worldCross = horizontal ? world.PixelHeight : world.PixelWidth;
        var bounds = GetBounds(source.PixelWidth, source.PixelHeight, world.PixelWidth, world.PixelHeight, direction, percent);
        var depth = horizontal ? bounds.Width - world.PixelWidth : bounds.Height - world.PixelHeight;
        var maxDepth = recipeVersion == LegacyRecipe ? sourceAxis : (sourceAxis + 2) / 3;
        var crossStep = Math.Min(sourceCross, maximumSide);
        var overlap = Math.Min(96, crossStep / 8);
        var tiles = new List<Tile>();

        // Keep each new strip small enough that the reference remains mostly visible scenery.
        for (var added = 0; added < depth;)
        {
            var step = Math.Min(maxDepth, depth - added);
            var edge = before ? depth - added : worldAxis + added;
            var outside = before ? edge - step : edge;
            var inside = before ? edge : edge - sourceAxis;
            for (var start = 0; start < worldCross;)
            {
                var end = Math.Min(worldCross, start + crossStep);
                var first = Math.Max(0, start - overlap);
                var last = Math.Min(worldCross, end + overlap);
                Int32Rect Region(int a, int c, int axisSize, int crossSize) => horizontal
                    ? new(a, c, axisSize, crossSize) : new(c, a, crossSize, axisSize);
                tiles.Add(new(Region(Math.Min(inside, outside), first, sourceAxis + step, last - first),
                    Region(inside, first, sourceAxis, last - first), Region(outside, start, step, end - start),
                    first < start ? Region(outside, first, step, start - first) : null));
                start = end;
            }
            added += step;
        }
        return new(bounds.Width, bounds.Height, bounds.WorldX, bounds.WorldY, tiles.ToArray());
    }

    internal static byte[] BeginRaster(BitmapSource world, Layout layout)
    {
        var stride = layout.Width * BytesPerPixel;
        var pixels = new byte[checked(stride * layout.Height)];
        ToBgra(world).CopyPixels(Int32Rect.Empty, pixels, stride, layout.WorldY * stride + layout.WorldX * BytesPerPixel);
        return pixels;
    }

    internal static void MakeReference(string path, Tile tile, byte[] raster, int rasterWidth, int width, int height,
        CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(path);
        if (File.Exists(path)) return; // The initial atomic input remains identical on resume.
        var pixels = new byte[checked(tile.Input.Width * tile.Input.Height * BytesPerPixel)];
        MemoryMarshal.Cast<byte, uint>(pixels.AsSpan()).Fill(Placeholder);
        void Pull(Int32Rect rectangle)
        {
            var length = rectangle.Width * BytesPerPixel;
            for (var row = 0; row < rectangle.Height; row++)
            {
                token.ThrowIfCancellationRequested();
                var from = ((rectangle.Y + row) * rasterWidth + rectangle.X) * BytesPerPixel;
                var to = ((rectangle.Y + row - tile.Input.Y) * tile.Input.Width + rectangle.X - tile.Input.X) * BytesPerPixel;
                raster.AsSpan(from, length).CopyTo(pixels.AsSpan(to, length));
            }
        }
        Pull(tile.Context);
        if (tile.JoinedEdge is { } joined) Pull(joined);
        var reference = Resize(CreateBitmap(pixels, tile.Input.Width, tile.Input.Height), width, height);
        WritePng(path, reference, null, token);
    }

    internal static void PasteGenerated(string path, Tile tile, byte[] raster, int rasterWidth, CancellationToken token,
        IProgress<ThrowingGameExpansionPreview>? preview = null)
    {
        token.ThrowIfCancellationRequested();
        using var stream = OpenRead(path);
        var bitmap = ToBgra(Resize(Decode(stream), tile.Input.Width, tile.Input.Height));
        var target = tile.Target;
        var area = new Int32Rect(target.X - tile.Input.X, target.Y - tile.Input.Y, target.Width, target.Height);
        var stride = rasterWidth * BytesPerPixel;
        bitmap.CopyPixels(area, raster, stride, target.Y * stride + target.X * BytesPerPixel);
        token.ThrowIfCancellationRequested();
        if (preview is not null)
        {
            var patch = ProjectPreview(tile, bitmap) with { IsFinal = true };
            token.ThrowIfCancellationRequested();
            preview.Report(patch);
        }
    }

    internal static ThrowingGameExpansionPreview ProjectPreview(Tile tile, BitmapSource frame)
    {
        var width = frame.PixelWidth;
        var height = frame.PixelHeight;
        var localX = tile.Target.X - tile.Input.X;
        var localY = tile.Target.Y - tile.Input.Y;
        var left = (int)((long)localX * width / tile.Input.Width);
        var top = (int)((long)localY * height / tile.Input.Height);
        var right = (int)(((long)(localX + tile.Target.Width) * width + tile.Input.Width - 1) / tile.Input.Width);
        var bottom = (int)(((long)(localY + tile.Target.Height) * height + tile.Input.Height - 1) / tile.Input.Height);
        var crop = new CroppedBitmap(frame, new(left, top, right - left, bottom - top));
        var scale = Math.Min(1, (double)PreviewMaximumSide / Math.Max(crop.PixelWidth, crop.PixelHeight));
        var display = ToBgra(Resize(crop, Math.Max(1, (int)Math.Round(crop.PixelWidth * scale)),
            Math.Max(1, (int)Math.Round(crop.PixelHeight * scale))));
        var stride = display.PixelWidth * BytesPerPixel;
        var pixels = new byte[stride * display.PixelHeight];
        display.CopyPixels(pixels, stride, 0);
        var detached = CreateBitmap(pixels, display.PixelWidth, display.PixelHeight);
        detached.Freeze();
        return new(tile.Target, detached);
    }

    internal static string Prompt(Tile tile, ThrowingGameExpansionDirection direction, int recipeVersion, string? wishes = null)
    {
        var edge = tile.JoinedEdge is not null ? " Match the continuation already visible along one end." : "";
        if (recipeVersion == CurrentRecipe)
        {
            var side = direction switch
            {
                ThrowingGameExpansionDirection.Left => "left",
                ThrowingGameExpansionDirection.Right => "right",
                ThrowingGameExpansionDirection.Up => "top",
                _ => "bottom"
            };
            var preferences = string.IsNullOrWhiteSpace(wishes)
                ? "Avoid empty wash, blank bands, added fog, fading, borders, text and interface. "
                : "Avoid visible seams, blank padding, borders and interface. Follow these wishes for the new strip only:\n"
                    + wishes.Trim() + "\n";
            return $"Outpaint the gray margin at the {side} of image 1. Continue the nearby scenery outward all the way to the {side} border. "
                + "Carry visible terrain, surfaces, outlines and small details through the seam and across the entire new strip. "
                + "Match the reference camera, perspective, scale, lighting, colors and art style. Maintain the local detail density "
                + "from the seam to the outermost pixels. " + preferences
                + "Keep the painted area in its current position. Return the whole image." + edge;
        }
        return "Extend the existing game scenery into the neutral gray placeholder in image 1. "
            + "Continue the scenery and all boundaries naturally through the edges of the existing image. "
            + "Keep the same camera angle, perspective, lighting, scale, art style and materials. "
            + "Fill the entire gray area, without a frame, borders, text or interface. "
            + "Keep the existing painted content in place and return the entire canvas." + edge;
    }

    private static BitmapSource ToBgra(BitmapSource bitmap) => bitmap.Format == PixelFormats.Bgra32
        ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);

    private static BitmapSource Resize(BitmapSource bitmap, int width, int height)
    {
        if (bitmap.PixelWidth == width && bitmap.PixelHeight == height) return bitmap;
        return new TransformedBitmap(bitmap, new ScaleTransform((double)width / bitmap.PixelWidth,
            (double)height / bitmap.PixelHeight));
    }

    private static BitmapSource CreateBitmap(byte[] pixels, int width, int height) =>
        BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * BytesPerPixel);

    private static BitmapSource Decode(Stream stream) => BitmapDecoder.Create(stream,
        BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];

    internal static async Task<BitmapSource> ReadVerifiedAsync(string path, string expectedHash, CancellationToken token)
    {
        await using var stream = OpenRead(path);
        var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
        if (hash != expectedHash) throw new BackgroundOperationFailedException("Generation.ReferenceChanged");
        return await Task.Run(() =>
        {
            stream.Position = 0;
            var bitmap = Decode(stream);
            bitmap.Freeze();
            return bitmap;
        }, token);
    }

    internal static void WritePng(string path, BitmapSource bitmap, OutputProvenance? facts, CancellationToken token)
    {
        SafeUpdatePath.RejectLinks(path);
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            token.ThrowIfCancellationRequested();
            using (var stream = new FileStream(stage, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                encoder.Save(stream);
                stream.Flush(true);
            }
            if (facts is not null)
                PngMetadataWriter.Write(stage, new Dictionary<string, string>
                {
                    ["LOPATA.Provenance"] = facts.Json(),
                    ["XML:com.adobe.xmp"] = facts.Xmp()
                }, token);
            token.ThrowIfCancellationRequested();
            File.Move(stage, path, overwrite: true);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }

    internal static string ComponentIdentity(IEnumerable<ManagedModelArtifactCard> cards)
    {
        var values = cards.OrderBy(card => card.ModelArtifactId, StringComparer.Ordinal).Select(card =>
            string.Join('|', card.ModelArtifactId, card.Revision,
                string.Join(',', card.Files.OrderBy(file => file.RelativePath, StringComparer.Ordinal)
                    .Select(file => file.Sha256))));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', values))));
    }

    private static Job ReadJob(BackgroundOperationState state)
    {
        var job = state.Input.Deserialize<Job>();
        if (state.Kind != BackgroundKind || job is null || !Guid.TryParseExact(job.Id, "N", out _)
            || job.Id != state.Id || job.ProjectId != state.Project
            || job.RecipeVersion is not (LegacyRecipe or CurrentRecipe)
            || !Path.IsPathFullyQualified(job.SourcePath) || !Path.IsPathFullyQualified(job.WorldPath))
            throw new InvalidDataException("Generation.InvalidInput");
        Validate(job.ProjectId, job.Direction, job.Percent);
        return job;
    }

    private static void Validate(string projectId, ThrowingGameExpansionDirection direction, int percent)
    {
        if (!Guid.TryParseExact(projectId, "N", out _) || !Enum.IsDefined(direction) || percent is < 1 or > 500)
            throw new ArgumentException("Generation.InvalidInput");
    }

    private static string Workspace(string id) => ManagedWorkStorage.Current.Job(Family, id, temporary: true);
    private static bool SamePath(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static FileStream OpenRead(string path)
    {
        SafeUpdatePath.RejectLinks(path);
        return File.OpenRead(path);
    }

    internal static async Task<string> HashAsync(string path, CancellationToken token)
    {
        await using var stream = OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, token));
    }
}
