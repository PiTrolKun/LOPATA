using System.Collections.ObjectModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    private const string DocumentFile = "professional-image.json";
    private const int Schema = 1;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly string _root;

    internal ProfessionalImageStore(string rootDir) => _root = Path.GetFullPath(rootDir);

    internal ProfessionalImageProject Create(string name, string modelId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var now = DateTimeOffset.UtcNow;
        var id = NewId();
        var folder = Path.Combine(_root, id);
        Directory.CreateDirectory(folder);
        var document = new ProfessionalImageDocument(Schema, 0, id, name.Trim(), modelId, now, now, null,
            [], [], [], [], new(StringComparer.Ordinal), null);
        var project = new ProfessionalImageProject(folder, document);
        WriteAtomically(Path.Combine(folder, DocumentFile), JsonSerializer.SerializeToUtf8Bytes(document, Json), replace: false);
        SetCurrentProject(folder);
        return project;
    }

    internal ProfessionalImageProject Open(string folder, bool makeCurrent = true)
    {
        var path = Path.GetFullPath(folder);
        var document = ReadDocument(path);
        Validate(document);
        document = document with
        {
            Versions = Array.AsReadOnly(document.Versions.Select(item => item with
            {
                Provenance = item.Provenance is null ? null : Snapshot(item.Provenance),
                Layers = SnapshotLayers(item.Layers),
                ProtectedRegions = Array.AsReadOnly(item.ProtectedRegions.ToArray())
            }).ToArray()),
            Candidates = Array.AsReadOnly(document.Candidates.Select(item => item with { Provenance = Snapshot(item.Provenance) }).ToArray()),
            Pins = Array.AsReadOnly(document.Pins.ToArray()),
            References = Array.AsReadOnly(document.References.ToArray())
        };
        var project = new ProfessionalImageProject(path, document);
        if (makeCurrent) SetCurrentProject(path);
        return project;
    }

    internal IReadOnlyList<ProfessionalImageProject> List()
    {
        if (!Directory.Exists(_root)) return [];
        var projects = new List<ProfessionalImageProject>();
        foreach (var folder in Directory.EnumerateDirectories(_root))
        {
            if (TryOpen(folder) is { } project) projects.Add(project);
        }
        return projects.OrderByDescending(item => item.ModifiedAt).ToArray();
    }

    internal ProfessionalImageProject? Current()
    {
        try
        {
            using var stream = OpenRead(Path.Combine(_root, "current.json"));
            return JsonSerializer.Deserialize<string>(stream, Json) is { Length: > 0 } folder ? TryOpen(folder) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal void Save(ProfessionalImageProject project)
    {
        lock (project.Gate)
        {
            Validate(project.Document);
            Commit(project, project.Document);
        }
    }

    internal ProfessionalImageVersion Import(ProfessionalImageProject project, string path) =>
        Import(project, ReadRaster(path));

    internal ProfessionalImageVersion Import(ProfessionalImageProject project, LayerSource source)
    {
        lock (project.Gate)
        {
            var version = new ProfessionalImageVersion(NewId(), null, source.Name, DateTimeOffset.UtcNow, WriteAsset(project, source));
            Commit(project, project.Document with { CurrentVersionId = version.Id, Versions = Append(project.Versions, version) });
            return version;
        }
    }

    internal ProfessionalImageCandidate AddCandidate(ProfessionalImageProject project, ProfessionalImageVersion? sourceVersion,
        string path, ProfessionalImageProvenance provenance, ProfessionalImageRegion? allowedRect = null, string? candidateId = null,
        ProfessionalImageExpansion? expansion = null, bool transparentLayer = false, bool fitForegroundToArea = false)
    {
        lock (project.Gate)
        {
            var id = candidateId ?? NewId();
            if (!Guid.TryParseExact(id, "N", out _)) throw new InvalidDataException("ProfessionalImages.InvalidProject");
            var source = sourceVersion is null ? null : FindVersion(project, sourceVersion.Id);
            if (fitForegroundToArea && (!transparentLayer || source is null || allowedRect is null || expansion is not null))
                throw new InvalidDataException("ProfessionalImages.InvalidRegion");
            if (expansion is null) ValidateStoredSelection(project, source?.Asset, allowedRect);
            else ValidateCandidateExpansion(source, allowedRect, expansion);
            if (project.Candidates.FirstOrDefault(item => item.Id == id) is { } existing)
            {
                if (existing.SourceVersionId != source?.Id || existing.AllowedRegion != allowedRect || existing.Expansion != expansion ||
                    existing.TransparentLayer != transparentLayer ||
                    (existing.Provenance.Parameters.GetValueOrDefault("sceneObjectFitToArea") == "true") != fitForegroundToArea ||
                    existing.Provenance.Operation != provenance.Operation || existing.Provenance.ModelId != provenance.ModelId)
                    throw new InvalidDataException("ProfessionalImages.InvalidProject");
                GetAssetPath(project, existing);
                return existing;
            }
            var raster = ReadRaster(path);
            if (!fitForegroundToArea) ValidateCandidateSize(source, allowedRect, expansion, raster.Width, raster.Height);
            if (transparentLayer && !NormalizeTransparentBackground(raster.Pixels))
                throw new BackgroundOperationFailedException("ProfessionalImage.TransparencyMissing");
            if (fitForegroundToArea) raster = FitSceneObject(raster, allowedRect!);
            var candidate = new ProfessionalImageCandidate(id, source?.Id, raster.Name, DateTimeOffset.UtcNow, WriteAsset(project, raster),
                allowedRect, Snapshot(provenance)) { Expansion = expansion, TransparentLayer = transparentLayer };
            Commit(project, project.Document with { Candidates = Append(project.Candidates, candidate) });
            return candidate;
        }
    }

    internal ProfessionalImageReference AddReference(ProfessionalImageProject project, string path, string role,
        ProfessionalImageRegion? targetRegion = null, ProfessionalImageObjectOrigin? objectOrigin = null, string? name = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(role);
        if (objectOrigin is not null && !objectOrigin.IsValid())
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        lock (project.Gate)
        {
            ValidateStoredSelection(project, project.CurrentVersion?.Asset, targetRegion);
            var source = objectOrigin is null ? ReadRaster(path) : ProfessionalImageObjectLibrary.ReadRaster(path);
            var reference = new ProfessionalImageReference(NewId(), name ?? source.Name, role, WriteAsset(project, source), targetRegion, objectOrigin);
            Commit(project, project.Document with { References = Append(project.References, reference) });
            return reference;
        }
    }

    internal bool RemoveReference(ProfessionalImageProject project, string id)
    {
        lock (project.Gate)
        {
            var remaining = project.References.Where(item => item.Id != id).ToArray();
            if (remaining.Length == project.References.Count) return false;
            Commit(project, project.Document with { References = Array.AsReadOnly(remaining) });
            return true;
        }
    }

    internal ProfessionalImagePin AddPin(ProfessionalImageProject project, ProfessionalImageRegion rectangle, string label = "")
    {
        lock (project.Gate)
        {
            var current = RequireCurrent(project);
            ValidateStoredSelection(project, current.Asset, rectangle);
            var pin = new ProfessionalImagePin(NewId(), current.Id, rectangle, label);
            Commit(project, project.Document with { Pins = Append(project.Pins, pin) });
            return pin;
        }
    }

    internal bool RemovePin(ProfessionalImageProject project, string pinId)
    {
        lock (project.Gate)
        {
            var remaining = project.Pins.Where(item => item.Id != pinId).ToArray();
            if (remaining.Length == project.Pins.Count) return false;
            Commit(project, project.Document with { Pins = Array.AsReadOnly(remaining) });
            return true;
        }
    }

    internal ProfessionalImageVersion SetCurrentVersion(ProfessionalImageProject project, string versionId)
    {
        lock (project.Gate)
        {
            var version = FindVersion(project, versionId);
            if (project.CurrentVersionId != versionId) Commit(project, project.Document with { CurrentVersionId = versionId });
            return version;
        }
    }

    internal ProfessionalImageVersion? Undo(ProfessionalImageProject project)
    {
        lock (project.Gate)
        {
            return project.CurrentVersion?.UndoTargetId is { } target ? SetCurrentVersion(project, target) : project.CurrentVersion;
        }
    }

    internal IReadOnlyList<ProfessionalImageVersion> GetLineage(ProfessionalImageProject project, ProfessionalImageVersion version)
    {
        lock (project.Gate)
        {
            var index = project.Versions.ToDictionary(item => item.Id, StringComparer.Ordinal);
            if (!index.TryGetValue(version.Id, out var item)) throw new InvalidDataException("ProfessionalImages.InvalidProject");
            var lineage = new List<ProfessionalImageVersion> { item };
            while (item.ParentId is { } parentId)
            {
                item = index[parentId];
                lineage.Add(item);
            }
            lineage.Reverse();
            return lineage;
        }
    }

    internal BitmapSource GetBitmap(ProfessionalImageProject project, ProfessionalImageVersion version) =>
        MakeBitmap(ReadAsset(project, FindVersion(project, version.Id).Asset));

    internal BitmapSource GetBitmap(ProfessionalImageProject project, ProfessionalImageCandidate candidate) =>
        MakeBitmap(ReadAsset(project, FindCandidate(project, candidate.Id).Asset));

    internal BitmapSource GetBitmap(ProfessionalImageProject project, ProfessionalImageReference reference) =>
        MakeBitmap(ReadAsset(project, FindReference(project, reference.Id).Asset));

    internal string GetAssetPath(ProfessionalImageProject project, ProfessionalImageVersion version) =>
        CheckedAssetPath(project, FindVersion(project, version.Id).Asset);

    internal string GetAssetPath(ProfessionalImageProject project, ProfessionalImageCandidate candidate) =>
        CheckedAssetPath(project, FindCandidate(project, candidate.Id).Asset);

    internal string GetAssetPath(ProfessionalImageProject project, ProfessionalImageReference reference) =>
        CheckedAssetPath(project, FindReference(project, reference.Id).Asset);

    private ProfessionalImageProject? TryOpen(string folder)
    {
        try { return Open(folder, makeCurrent: false); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private void SetCurrentProject(string folder)
    {
        Directory.CreateDirectory(_root);
        WriteAtomically(Path.Combine(_root, "current.json"), JsonSerializer.SerializeToUtf8Bytes(folder, Json));
    }

    private static ProfessionalImageDocument ReadDocument(string folder)
    {
        using var stream = OpenRead(Path.Combine(folder, DocumentFile));
        return JsonSerializer.Deserialize<ProfessionalImageDocument>(stream, Json)
            ?? throw new InvalidDataException("ProfessionalImages.InvalidProject");
    }

    private static void Commit(ProfessionalImageProject project, ProfessionalImageDocument next)
    {
        var documentPath = Path.Combine(project.RootFolder, DocumentFile);
        using var writeLock = new FileStream(documentPath + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        var saved = ReadDocument(project.RootFolder);
        if (saved.Id != project.Id || saved.Revision != project.Document.Revision)
            throw new IOException("ProfessionalImages.ProjectChanged");
        var document = next with { Revision = checked(saved.Revision + 1), ModifiedAt = DateTimeOffset.UtcNow };
        WriteAtomically(documentPath, JsonSerializer.SerializeToUtf8Bytes(document, Json));
        project.Document = document;
    }

    private static void Validate(ProfessionalImageDocument document)
    {
        if (document.Schema != Schema || document.Revision < 0 || !Guid.TryParseExact(document.Id, "N", out _) ||
            string.IsNullOrWhiteSpace(document.Name) || document.ModelId is null || document.Versions is null ||
            document.Candidates is null || document.Pins is null || document.References is null || document.Overrides is null)
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        var versions = new Dictionary<string, ProfessionalImageVersion>(StringComparer.Ordinal);
        foreach (var version in document.Versions)
        {
            if (version is null || !Guid.TryParseExact(version.Id, "N", out _) || versions.ContainsKey(version.Id))
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            ValidateAsset(version.Asset);
            var validCanvas = version.ParentId is { } parentId
                ? versions.TryGetValue(parentId, out var parent) && version.Canvas.Contains(parent.Canvas)
                : version.OriginX == 0 && version.OriginY == 0;
            if (!validCanvas || version.PreviousBasisId is { } previous &&
                (version.ParentId is not null || !versions.ContainsKey(previous)))
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            ValidateLayers(version.Layers, version.Canvas);
            versions.Add(version.Id, version);
            ValidateSelection(version.Asset, version.AppliedRegion);
            if (version.ProtectedRegions is null || version.ProtectedRegions.Any(region => region is null))
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            foreach (var protectedRegion in version.ProtectedRegions)
                ValidateSelection(version.Asset, protectedRegion);
        }
        if (document.CurrentVersionId is not null && !versions.ContainsKey(document.CurrentVersionId))
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        var candidates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var candidate in document.Candidates)
        {
            if (candidate is null || !Guid.TryParseExact(candidate.Id, "N", out _) || !candidates.Add(candidate.Id) ||
                candidate.Provenance is null)
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            ValidateAsset(candidate.Asset);
            ProfessionalImageVersion? source = null;
            if (candidate.SourceVersionId is { } sourceId && !versions.TryGetValue(sourceId, out source))
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            if (candidate.Expansion is { } expansion) ValidateCandidateExpansion(source, candidate.AllowedRegion, expansion);
            else ValidateSelection(source?.Asset, candidate.AllowedRegion);
            ValidateCandidateSize(source, candidate.AllowedRegion, candidate.Expansion, candidate.Width, candidate.Height);
        }
        if (document.Versions.Any(version => version.CandidateId is not null && !candidates.Contains(version.CandidateId)))
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        var pinIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pin in document.Pins)
        {
            if (pin is null || !Guid.TryParseExact(pin.Id, "N", out _) || !pinIds.Add(pin.Id) ||
                !versions.TryGetValue(pin.VersionId, out var version) || pin.Region is null)
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            ValidateSelection(version.Asset, pin.Region);
        }
        var referenceIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var reference in document.References)
        {
            if (reference is null || !Guid.TryParseExact(reference.Id, "N", out _) || !referenceIds.Add(reference.Id))
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            ValidateAsset(reference.Asset);
            if (reference.ObjectOrigin is { } origin && !origin.IsValid())
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            if (reference.TargetRegion?.MaskSha256 is { } hash && !IsMaskHash(hash))
                throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        }
        if (document.Appearance is { } appearance)
        {
            if (!versions.TryGetValue(appearance.VersionId, out var version) || appearance.Region is null)
                throw new InvalidDataException("ProfessionalImages.InvalidProject");
            ValidateSelection(version.Asset, appearance.Region);
        }
    }

    private static void ValidateAsset(ProfessionalImageAsset? asset)
    {
        if (asset?.Sha256 is not { Length: 64 } hash ||
            hash.Any(character => character is not (>= 'a' and <= 'f') and not (>= '0' and <= '9')) ||
            asset.Width < 1 || asset.Height < 1 || (long)asset.Width * asset.Height > LayerSource.MaxPixels)
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
    }

    private static void ValidateSelection(ProfessionalImageAsset? asset, ProfessionalImageRegion? selection)
    {
        if (selection is not null && (asset is null || !selection.Fits(asset.Width, asset.Height) ||
            selection.MaskSha256 is { } hash && !IsMaskHash(hash)))
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");
    }

    private static void ValidateCandidateExpansion(ProfessionalImageVersion? source, ProfessionalImageRegion? allowed,
        ProfessionalImageExpansion expansion)
    {
        if (source is null || allowed is null || !expansion.FitsSource(source) || !allowed.Fits(expansion.Width, expansion.Height) ||
            ProfessionalImageExpansion.FromSelection(source.Width, source.Height, allowed.Translate(-expansion.SourceX, -expansion.SourceY)) != expansion)
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");
    }

    private static void ValidateCandidateSize(ProfessionalImageVersion? source, ProfessionalImageRegion? allowed,
        ProfessionalImageExpansion? expansion, int width, int height)
    {
        var compatible = expansion is not null ? width == expansion.Width && height == expansion.Height
            : source is null || width == source.Width && height == source.Height || width == allowed?.Width && height == allowed?.Height;
        if (!compatible) throw new InvalidDataException("ProfessionalImages.IncompatibleCanvas");
    }

    private static string AssetPath(ProfessionalImageProject project, ProfessionalImageAsset asset)
    {
        ValidateAsset(asset);
        return Path.Combine(project.RootFolder, "assets", asset.Sha256 + ".png");
    }

    private static string CheckedAssetPath(ProfessionalImageProject project, ProfessionalImageAsset asset)
    {
        var path = AssetPath(project, asset);
        using var stream = OpenAsset(path);
        if (stream.Length is <= 0 or > LayerSource.MaxInputBytes)
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        if (!Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(asset.Sha256, StringComparison.Ordinal))
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        return path;
    }

    private static LayerSource ReadAsset(ProfessionalImageProject project, ProfessionalImageAsset asset)
    {
        var path = AssetPath(project, asset);
        using var stream = OpenAsset(path);
        var bytes = ReadRasterBytes(stream);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != asset.Sha256)
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        var raster = asset.Width == 1 || asset.Height == 1 ? ProfessionalImageObjectLibrary.ReadRaster(path, bytes)
            : LayerSource.Load(path, bytes);
        if (raster.Width != asset.Width || raster.Height != asset.Height)
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        return raster;
    }

    private static ProfessionalImageAsset WriteAsset(ProfessionalImageProject project, LayerSource raster)
    {
        var png = raster.Encode(raster.Frame, forModel: false);
        if (png.Length > LayerSource.MaxInputBytes) throw new InvalidDataException("ImageLayers.InvalidImage");
        var asset = new ProfessionalImageAsset(Convert.ToHexStringLower(SHA256.HashData(png)), raster.Width, raster.Height);
        var path = AssetPath(project, asset);
        var directory = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(directory);
        if (File.GetAttributes(directory).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        try
        {
            if (!File.Exists(path)) WriteAtomically(path, png, replace: false);
        }
        catch (IOException) when (File.Exists(path)) { }
        CheckedAssetPath(project, asset);
        return asset;
    }

    private static LayerSource ReadRaster(string path)
    {
        using var stream = OpenRead(path);
        return LayerSource.Load(path, ReadRasterBytes(stream));
    }

    private static bool NormalizeTransparentBackground(Span<byte> pixels)
    {
        var transparent = 0;
        var visible = false;
        var minimum = Math.Max(1, pixels.Length / 400);
        for (int i = 3; i < pixels.Length; i += 4)
        {
            var alpha = pixels[i];
            if (alpha <= 8)
            {
                pixels.Slice(i - 3, 4).Clear();
                transparent++;
            }
            else if (alpha >= 32) visible = true;
        }
        return visible && transparent >= minimum;
    }

    private static byte[] ReadRasterBytes(FileStream stream)
    {
        if (stream.Length is <= 0 or > LayerSource.MaxInputBytes) throw new InvalidDataException("ImageLayers.InvalidImage");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        return bytes;
    }

    private static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

    private static FileStream OpenAsset(string path)
    {
        if (File.GetAttributes(Path.GetDirectoryName(path)!).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        return OpenRead(path);
    }

    private static void WriteAtomically(string path, byte[] bytes, bool replace = true)
    {
        var temporary = path + "." + NewId() + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, replace);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    private static string NewId() => Guid.NewGuid().ToString("N");
    private static ReadOnlyCollection<T> Append<T>(IEnumerable<T> items, T item) => Array.AsReadOnly(items.Append(item).ToArray());

    private static ProfessionalImageVersion RequireCurrent(ProfessionalImageProject project) =>
        project.CurrentVersion ?? throw new InvalidDataException("ProfessionalImages.NoCurrentVersion");

    private static ProfessionalImageVersion FindVersion(ProfessionalImageProject project, string id) =>
        project.Versions.FirstOrDefault(item => item.Id == id) ?? throw new InvalidDataException("ProfessionalImages.InvalidProject");

    private static ProfessionalImageCandidate FindCandidate(ProfessionalImageProject project, string id) =>
        project.Candidates.FirstOrDefault(item => item.Id == id) ?? throw new InvalidDataException("ProfessionalImages.InvalidProject");

    private static ProfessionalImageReference FindReference(ProfessionalImageProject project, string id) =>
        project.References.FirstOrDefault(item => item.Id == id) ?? throw new InvalidDataException("ProfessionalImages.InvalidProject");

    private static ProfessionalImageProvenance Snapshot(ProfessionalImageProvenance provenance) => provenance with
    {
        References = Array.AsReadOnly(provenance.References.ToArray()),
        Parameters = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(provenance.Parameters)),
        Components = new ReadOnlyDictionary<string, string>(new Dictionary<string, string>(provenance.Components))
    };
}
