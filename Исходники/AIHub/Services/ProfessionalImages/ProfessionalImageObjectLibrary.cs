using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using Lopata.Updates;
using SkiaSharp;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageObjectOrigin(string ObjectId, string SourceProjectId,
    string? SourceVersionId, string? SourceCandidateId, ProfessionalImageRegion SourceRegion,
    string SourceMaskHash, string? SegmentationId, string? SegmentationRevision,
    string? ModelId = null, string? ModelRevision = null, string? EngineSet = null, string? EngineRevision = null)
{
    internal bool IsValid() =>
        Guid.TryParseExact(ObjectId, "N", out _) && Guid.TryParseExact(SourceProjectId, "N", out _) &&
        (SourceVersionId is null || Guid.TryParseExact(SourceVersionId, "N", out _)) &&
        (SourceCandidateId is null || Guid.TryParseExact(SourceCandidateId, "N", out _)) &&
        (SourceVersionId is not null || SourceCandidateId is not null) &&
        SourceRegion is { X: >= 0, Y: >= 0, Width: > 0, Height: > 0 } &&
        ProfessionalImageObjectLibrary.IsHash(SourceMaskHash) &&
        SafeIdentity(ModelId) == ModelId && SafeIdentity(ModelRevision) == ModelRevision &&
        SafeIdentity(EngineSet) == EngineSet && SafeIdentity(EngineRevision) == EngineRevision;

    internal static string? SafeIdentity(string? value) => value is { Length: > 0 and <= 256 } &&
        value.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '_' or '-' or '+')
            ? value : null;
}

internal sealed record ProfessionalImageLibraryObject(
    string Id, string Name, DateTimeOffset CreatedAt, ProfessionalImageAsset Asset, ProfessionalImageObjectOrigin Origin)
{
    public int Width => Asset.Width;
    public int Height => Asset.Height;
}

/// <summary>Owns named lossless cutouts independently of the projects that produced them.</summary>
internal sealed class ProfessionalImageObjectLibrary(string libraryRoot)
{
    private static readonly string Version = typeof(ProfessionalImageObjectLibrary).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";
    private readonly string _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(libraryRoot));

    internal ProfessionalImageLibraryObject Save(string name, BitmapSource basis, LayerMask selection,
        string projectId, string? versionId, string? candidateId = null, string? segmentationId = null,
        string? segmentationRevision = null, CancellationToken token = default, ProfessionalImageProvenance? sourceProvenance = null)
    {
        name = name.Trim();
        if (name.Length == 0) throw new ArgumentException("ProfessionalImage.ObjectNameRequired");
        var width = basis.PixelWidth;
        var height = basis.PixelHeight;
        if (width < 1 || height < 1 || (long)width * height > LayerSource.MaxPixels || selection.Length != width * height)
            throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
        var bounds = selection.Bounds(width);
        if (bounds.IsEmpty) throw new InvalidDataException("ProfessionalImage.NeedRegion");
        var id = Guid.NewGuid().ToString("N");
        var origin = new ProfessionalImageObjectOrigin(id, projectId, versionId, candidateId,
            new(bounds.X, bounds.Y, bounds.Width, bounds.Height), selection.Key, segmentationId, segmentationRevision,
            ProfessionalImageObjectOrigin.SafeIdentity(sourceProvenance?.ModelId),
            ProfessionalImageObjectOrigin.SafeIdentity(sourceProvenance?.ModelRevision),
            ProfessionalImageObjectOrigin.SafeIdentity(sourceProvenance?.EngineSet),
            ProfessionalImageObjectOrigin.SafeIdentity(sourceProvenance?.EngineRevision));
        if (!origin.IsValid()) throw new InvalidDataException("ProfessionalImage.ObjectInvalid");

        var source = basis.Format == PixelFormats.Bgra32 ? basis : new FormatConvertedBitmap(basis, PixelFormats.Bgra32, null, 0);
        var stride = bounds.Width * 4;
        var pixels = new byte[stride * bounds.Height];
        source.CopyPixels(new Int32Rect(bounds.X, bounds.Y, bounds.Width, bounds.Height), pixels, stride, 0);
        for (var y = 0; y < bounds.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            var index = (bounds.Top + y) * width + bounds.Left;
            for (var x = 0; x < bounds.Width; x++)
                if (!selection[index + x]) pixels.AsSpan(y * stride + x * 4, 4).Clear();
        }
        var raster = new LayerSource(name, [], bounds.Width, bounds.Height, pixels);
        var bytes = raster.Encode(raster.Frame, forModel: false);
        if (bytes.Length > LayerSource.MaxInputBytes) throw new InvalidDataException("ImageLayers.InvalidImage");
        token.ThrowIfCancellationRequested();
        var item = new ProfessionalImageLibraryObject(id, name, DateTimeOffset.UtcNow,
            new(Hash(bytes), bounds.Width, bounds.Height), origin);
        WriteAsset(item.Asset, bytes);
        WriteNew(EntryPath(id), JsonSerializer.SerializeToUtf8Bytes(item));
        return item;
    }

    internal IReadOnlyList<ProfessionalImageLibraryObject> List()
    {
        var entries = Path.Combine(_root, "objects");
        SafeUpdatePath.RejectLinks(entries);
        return !Directory.Exists(entries) ? [] : Directory.EnumerateFiles(entries, "*.json")
            .Select(path => Load(Path.GetFileNameWithoutExtension(path)))
            .OrderByDescending(item => item.CreatedAt)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .ToArray();
    }

    internal string GetPath(string id)
    {
        var item = Load(id);
        var path = AssetPath(item.Asset);
        VerifyAsset(path, item.Asset);
        return path;
    }

    internal BitmapSource GetImage(string id)
    {
        var item = Load(id);
        var path = AssetPath(item.Asset);
        var bytes = ReadPngBytes(path);
        if (Hash(bytes) != item.Asset.Sha256) throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
        var raster = ReadRaster(path, bytes);
        if (raster.Width != item.Width || raster.Height != item.Height)
            throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
        var result = BitmapSource.Create(raster.Width, raster.Height, 96, 96, PixelFormats.Bgra32,
            null, raster.Pixels, raster.Width * 4);
        result.Freeze();
        return result;
    }

    internal void Export(string id, string destination, string? author = null)
    {
        var item = Load(id);
        destination = Path.GetFullPath(destination);
        var relative = Path.GetRelativePath(_root, destination);
        if (relative != ".." && !Path.IsPathFullyQualified(relative) &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException("ProfessionalImage.ObjectExportOutsideLibrary");
        SafeUpdatePath.RejectLinks(destination);
        var creator = ImageGenerationMetadata.Author(author);
        var metadata = new Dictionary<string, string>
        {
            ["Software"] = "LOPATA",
            ["LOPATA_PRODUCER"] = "LOPATA " + Version,
            ["Author"] = creator,
            ["Creation Time"] = item.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
            ["LOPATA"] = JsonSerializer.Serialize(new
            {
                Schema = 1, Program = "LOPATA", ProgramVersion = Version, Author = creator,
                Scenario = ProfessionalImageExecutor.Scenario, Operation = "export-object-png",
                item.CreatedAt, ExportedAt = DateTimeOffset.UtcNow, item.Width, item.Height, item.Origin,
                AssetSha256 = item.Asset.Sha256
            })
        };
        var staged = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var path = AssetPath(item.Asset);
            using (var source = OpenPng(path))
            {
                if (Convert.ToHexStringLower(SHA256.HashData(source)) != item.Asset.Sha256)
                    throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
                source.Position = 0;
                using var output = new FileStream(staged, FileMode.CreateNew);
                source.CopyTo(output);
            }
            PngMetadataWriter.Write(staged, metadata);
            File.Move(staged, destination, overwrite: true);
        }
        finally { File.Delete(staged); }
    }

    // Library PNGs are tightly cropped, including 1-pixel dimensions, and are already orientation-normalized.
    internal static LayerSource ReadRaster(string path, byte[]? verifiedBytes = null)
    {
        var bytes = verifiedBytes ?? ReadPngBytes(path);
        using var data = SKData.CreateCopy(bytes);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png || codec.FrameCount > 1 ||
            codec.Info.Width < 1 || codec.Info.Height < 1 || (long)codec.Info.Width * codec.Info.Height > LayerSource.MaxPixels)
            throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        if (codec.GetPixels(info, bitmap.GetPixels()) != SKCodecResult.Success)
            throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
        return new(Path.GetFileName(path), bytes, info.Width, info.Height, bitmap.Bytes);
    }

    internal static bool IsHash(string? value) =>
        value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private ProfessionalImageLibraryObject Load(string id)
    {
        var path = EntryPath(id);
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path)) throw new FileNotFoundException("ProfessionalImage.ObjectMissing");
        using var stream = File.OpenRead(path);
        var item = JsonSerializer.Deserialize<ProfessionalImageLibraryObject>(stream);
        if (item is null || item.Id != id || string.IsNullOrWhiteSpace(item.Name) ||
            item.Origin is null || item.Origin.ObjectId != id || !item.Origin.IsValid() ||
            item.Asset is not { } asset || !IsHash(asset.Sha256) || asset.Width != item.Origin.SourceRegion.Width ||
            asset.Height != item.Origin.SourceRegion.Height || (long)asset.Width * asset.Height > LayerSource.MaxPixels)
            throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
        return item;
    }

    private string EntryPath(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
        return Path.Combine(_root, "objects", id + ".json");
    }

    private string AssetPath(ProfessionalImageAsset asset) => Path.Combine(_root, "assets", asset.Sha256 + ".png");

    private void WriteAsset(ProfessionalImageAsset asset, byte[] bytes)
    {
        var path = AssetPath(asset);
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path))
        {
            try { WriteNew(path, bytes); }
            catch (IOException) when (File.Exists(path)) { } // Concurrent writers can publish the same digest.
        }
        VerifyAsset(path, asset);
    }

    private static void VerifyAsset(string path, ProfessionalImageAsset asset)
    {
        using var stream = OpenPng(path);
        if (Convert.ToHexStringLower(SHA256.HashData(stream)) != asset.Sha256)
            throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
    }

    private static FileStream OpenPng(string path)
    {
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path)) throw new FileNotFoundException("ProfessionalImage.ObjectMissing");
        var stream = File.OpenRead(path);
        if (stream.Length is > 0 and <= LayerSource.MaxInputBytes) return stream;
        stream.Dispose();
        throw new InvalidDataException("ProfessionalImage.ObjectInvalid");
    }

    private static byte[] ReadPngBytes(string path)
    {
        using var stream = OpenPng(path);
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static void WriteNew(string path, byte[] bytes)
    {
        SafeUpdatePath.RejectLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var staged = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(staged, FileMode.CreateNew))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(staged, path);
        }
        finally { File.Delete(staged); }
    }

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
}
