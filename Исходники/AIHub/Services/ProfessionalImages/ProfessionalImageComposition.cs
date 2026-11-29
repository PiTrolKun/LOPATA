using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    internal ProfessionalImageVersion? TryApplyResult(ProfessionalImageProject project, ProfessionalImageCandidate candidate,
        string? basisAtSubmissionId)
    {
        lock (project.Gate)
        {
            if (project.CurrentVersionId != basisAtSubmissionId ||
                candidate.SourceVersionId is { } source && source != basisAtSubmissionId ||
                project.Versions.Any(version => version.CandidateId == candidate.Id))
                return null;
            try { return Accept(project, candidate); }
            catch (InvalidDataException error) when (error.Message == "ProfessionalImages.NoChanges") { return null; }
            catch (IOException error) when (error.Message == "ProfessionalImages.ProjectChanged") { return null; }
        }
    }

    internal ProfessionalImageAcceptancePreview PreviewAcceptance(ProfessionalImageProject project, ProfessionalImageCandidate candidate,
        ProfessionalImageRegion? rectangle = null, bool preferCandidate = true)
    {
        lock (project.Gate)
        {
            var result = Compose(project, FindCandidate(project, candidate.Id), rectangle, preferCandidate);
            return new(MakeBitmap(result.Raster), result.ChangedPixels, result.ProtectedPixels, result.OverlapPixels);
        }
    }

    internal ProfessionalImageVersion Accept(ProfessionalImageProject project, ProfessionalImageCandidate candidate,
        ProfessionalImageRegion? rectangle = null, bool preferCandidate = true)
    {
        lock (project.Gate)
        {
            candidate = FindCandidate(project, candidate.Id);
            var result = Compose(project, candidate, rectangle, preferCandidate);
            if (result.ChangedPixels == 0) throw new InvalidDataException("ProfessionalImages.NoChanges");
            var asset = result.ParentId is null ? candidate.Asset : WriteAsset(project, result.Raster);
            var appliedRegion = result.Selection is { } selected ? StoreCoverage(project, selected, asset.Width, asset.Height) : null;
            var layers = result.ParentId is { } parentId
                ? BuildAcceptanceLayers(project, FindVersion(project, parentId), candidate, result, asset) : null;
            var version = new ProfessionalImageVersion(NewId(), result.ParentId, candidate.Name, DateTimeOffset.UtcNow,
                asset, candidate.Id, appliedRegion, preferCandidate, candidate.Provenance,
                result.ChangedPixels, result.ProtectedPixels, result.OverlapPixels)
            {
                OriginX = result.Canvas.X,
                OriginY = result.Canvas.Y,
                PreviousBasisId = result.ParentId is null ? project.CurrentVersionId : null,
                ProtectedRegions = StoreProtection(project, result, asset.Width, asset.Height),
                Layers = layers
            };
            Commit(project, project.Document with { CurrentVersionId = version.Id, Versions = Append(project.Versions, version) });
            return version;
        }
    }

    internal BitmapSource HighlightCandidateChanges(ProfessionalImageProject project, ProfessionalImageCandidate candidate)
    {
        lock (project.Gate)
        {
            var result = Compose(project, FindCandidate(project, candidate.Id), null, preferCandidate: true);
            var after = MakeBitmap(result.Raster);
            if (project.CurrentVersion is not { } current || !result.Canvas.Contains(current.Canvas)) return after;
            var before = PlaceRaster(ReadAsset(project, current.Asset), current.Canvas, result.Canvas);
            return HighlightChanges(MakeBitmap(before), after);
        }
    }

    internal IReadOnlyList<ProfessionalImagePin> ActivePins(ProfessionalImageProject project, ProfessionalImageVersion version)
    {
        lock (project.Gate) return PinsForPreview(project, version, version.Canvas);
    }

    internal IReadOnlyList<ProfessionalImagePin> CandidatePins(ProfessionalImageProject project, ProfessionalImageCandidate candidate)
    {
        lock (project.Gate)
        {
            if (project.CurrentVersion is not { } current || candidate.SourceVersionId is not { } sourceId ||
                !GetLineage(project, current).Any(version => version.Id == sourceId)) return [];
            var layout = LayoutFor(candidate, FindVersion(project, sourceId), current);
            return PinsForPreview(project, current, layout.Preview);
        }
    }

    internal ProfessionalImageRegion? CandidateEditRegion(ProfessionalImageProject project, ProfessionalImageCandidate candidate)
    {
        lock (project.Gate)
        {
            if (candidate.AllowedRegion is not { } allowed || candidate.SourceVersionId is not { } sourceId ||
                project.CurrentVersion is not { } current || !GetLineage(project, current).Any(version => version.Id == sourceId))
                return candidate.AllowedRegion;
            var layout = LayoutFor(candidate, FindVersion(project, sourceId), current);
            if (layout.Source == layout.Preview) return allowed;
            var coverage = LoadCoverage(project, allowed, layout.Source, layout.Preview);
            return coverage is null ? null : StoreCoverage(project, coverage, layout.Preview.Width, layout.Preview.Height);
        }
    }

    internal ProfessionalImageRegion? AppearanceRegion(ProfessionalImageProject project, ProfessionalImageAppearance appearance,
        ProfessionalImageVersion version, ProfessionalImageCandidate? candidate = null)
    {
        lock (project.Gate)
        {
            var canvas = version.Canvas;
            if (candidate?.SourceVersionId is { } sourceId && GetLineage(project, version).Any(item => item.Id == sourceId))
                canvas = LayoutFor(candidate, FindVersion(project, sourceId), version).Preview;
            var origin = FindVersion(project, appearance.VersionId).Canvas;
            if (origin == canvas) return appearance.Region;
            var coverage = LoadCoverage(project, appearance.Region, origin, canvas);
            return coverage is null ? null : StoreCoverage(project, coverage, canvas.Width, canvas.Height);
        }
    }

    internal static BitmapSource HighlightChanges(BitmapSource before, BitmapSource after)
    {
        if (before.PixelWidth != after.PixelWidth || before.PixelHeight != after.PixelHeight)
            throw new InvalidDataException("ProfessionalImages.IncompatibleCanvas");
        var beforePixels = ReadBitmapPixels(before);
        var pixels = ReadBitmapPixels(after);
        var original = MemoryMarshal.Cast<byte, uint>(beforePixels.AsSpan());
        var highlighted = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
        for (var index = 0; index < highlighted.Length; index++)
        {
            if (original[index] != highlighted[index])
            {
                const uint pink = 0x00DD287B;
                var originalColor = highlighted[index] & 0x00FEFEFE;
                highlighted[index] = 0xFF000000 | ((originalColor >> 1) + ((pink & 0x00FEFEFE) >> 1));
            }
        }
        return MakeBitmap(after.PixelWidth, after.PixelHeight, pixels);
    }

    private Acceptance Compose(ProfessionalImageProject project, ProfessionalImageCandidate candidate,
        ProfessionalImageRegion? rectangle, bool preferCandidate)
    {
        if (candidate.SourceVersionId is null)
        {
            ValidateSelection(null, rectangle);
            var generated = ReadAsset(project, candidate.Asset);
            if (candidate.TransparentLayer && project.CurrentVersion is { } basis)
                return ComposeGeneratedLayer(project, basis, generated);
            var generatedCanvas = new ProfessionalImageCanvas(0, 0, generated.Width, generated.Height);
            return new(generated, generatedCanvas, null, null, [], generated.Width * generated.Height, 0, 0);
        }

        var current = RequireCurrent(project);
        var lineage = GetLineage(project, current);
        var source = lineage.FirstOrDefault(version => version.Id == candidate.SourceVersionId)
            ?? throw new InvalidDataException("ProfessionalImages.CandidateNotForCurrent");
        var original = ReadAsset(project, current.Asset);
        var layout = LayoutFor(candidate, source, current);
        if (rectangle is not null && !rectangle.Fits(layout.Preview.Width, layout.Preview.Height))
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        var allowedCoverage = LoadCoverage(project, layout.Allowed, layout.Source, layout.Preview)!;
        var selected = rectangle is null ? allowedCoverage
            : IntersectCoverage(allowedCoverage, LoadCoverage(project, rectangle, layout.Preview, layout.Preview)!,
                layout.Preview.Width, layout.Preview.Height);
        if (selected is null) return new(original, current.Canvas, current.Id, null, [], 0, 0, 0);
        var canvas = current.Canvas.Include(selected.Region.Translate(layout.Preview.X, layout.Preview.Y));
        selected = TranslateCoverage(selected, layout.Preview, canvas)!;
        var area = selected.Region;

        var allowsPinnedSelection = candidate.Expansion is null && candidate.AllowedRegion is not null &&
            candidate.Provenance.Parameters.GetValueOrDefault("allowPinnedSelection") == "true";
        var pins = allowsPinnedSelection ? [] : PinsInCanvas(project, current, canvas)
            .Where(pin => pin.Region.Intersect(area) is not null).ToArray();
        var earlier = lineage.SkipWhile(version => version.Id != candidate.SourceVersionId).Skip(1)
            .Where(version => version.AppliedRegion is not null)
            .Select(version => AcceptedInCanvas(project, version, canvas, area))
            .Where(item => item.HasValue).Select(item => item.GetValueOrDefault()).ToArray();
        var edited = ReadAsset(project, candidate.Asset);
        var raster = PlaceRaster(original, current.Canvas, canvas);
        var overlay = candidate.TransparentLayer ? new byte[raster.Pixels.Length] : null;
        var output = MemoryMarshal.Cast<byte, uint>(raster.Pixels.AsSpan());
        var input = MemoryMarshal.Cast<byte, uint>(edited.Pixels.AsSpan());
        var cropped = edited.Width != layout.Source.Width || edited.Height != layout.Source.Height;
        var offsetX = layout.Source.X - canvas.X + (cropped ? layout.Allowed.X : 0);
        var offsetY = layout.Source.Y - canvas.Y + (cropped ? layout.Allowed.Y : 0);
        var changed = 0;
        var protectedPixels = 0;
        var overlap = 0;
        for (var y = area.Y; y < area.Y + area.Height; y++)
        {
            var protectedRanges = pins.Where(pin => pin.SpansRow(y)).ToArray();
            var earlierRanges = earlier.Where(version => version.Area.SpansRow(y))
                .Select(version => new AcceptedCoverage(version.Area,
                    version.Protected.Where(pin => pin.SpansRow(y)).ToArray())).ToArray();
            var outputIndex = y * canvas.Width + area.X;
            var inputIndex = (y - offsetY) * edited.Width + area.X - offsetX;
            for (var x = area.X; x < area.X + area.Width; x++, outputIndex++, inputIndex++)
            {
                if (selected.Mask is { } mask && !mask[outputIndex]) continue;
                var nextPixel = input[inputIndex];
                if (overlay is null ? nextPixel == output[outputIndex] : (nextPixel >> 24) == 0) continue;
                if (InRanges(x, outputIndex, protectedRanges))
                {
                    protectedPixels++;
                    continue;
                }
                if (PreviouslyAccepted(x, outputIndex, earlierRanges))
                {
                    overlap++;
                    if (!preferCandidate) continue;
                }
                if (overlay is null) output[outputIndex] = nextPixel;
                else
                {
                    var foreground = edited.Pixels.AsSpan(inputIndex * 4, 4);
                    foreground.CopyTo(overlay.AsSpan(outputIndex * 4, 4));
                    ProfessionalImageObjectPlacement.Blend(foreground, raster.Pixels.AsSpan(outputIndex * 4, 4));
                }
                changed++;
            }
        }
        return new(raster, canvas, current.Id, selected, pins, changed, protectedPixels, overlap,
            overlay is null ? null : raster with { Pixels = overlay });
    }

    private Acceptance ComposeGeneratedLayer(ProfessionalImageProject project, ProfessionalImageVersion basis, LayerSource generated)
    {
        var source = new ProfessionalImageCanvas(basis.OriginX, basis.OriginY, generated.Width, generated.Height);
        var canvas = basis.Canvas.Include(source.Bounds);
        var raster = PlaceRaster(ReadAsset(project, basis.Asset), basis.Canvas, canvas);
        DrawLayer(raster.Pixels, canvas.Width, generated, source.X - canvas.X, source.Y - canvas.Y);
        var overlay = PlaceRaster(generated, source, canvas);
        return new(raster, canvas, basis.Id, null, [], generated.Width * generated.Height, 0, 0, overlay);
    }

    private static CompositionLayout LayoutFor(ProfessionalImageCandidate candidate, ProfessionalImageVersion source,
        ProfessionalImageVersion current)
    {
        var sourceCanvas = candidate.Expansion?.CanvasFrom(source) ?? source.Canvas;
        var allowed = candidate.AllowedRegion ?? sourceCanvas.Area;
        var preview = current.Canvas.Include(allowed.Translate(sourceCanvas.X, sourceCanvas.Y));
        return new(sourceCanvas, preview, allowed);
    }

    private IReadOnlyList<ProfessionalImagePin> PinsForPreview(ProfessionalImageProject project, ProfessionalImageVersion version,
        ProfessionalImageCanvas canvas)
    {
        var pins = new List<ProfessionalImagePin>();
        foreach (var (pin, pinnedVersion) in RelatedPins(project, version))
        {
            if (pinnedVersion.Canvas == canvas) pins.Add(pin);
            else if (LoadCoverage(project, pin.Region, pinnedVersion.Canvas, canvas) is { } coverage)
                pins.Add(pin with { Region = StoreCoverage(project, coverage, canvas.Width, canvas.Height) });
        }
        return pins;
    }

    private IEnumerable<Coverage> PinsInCanvas(ProfessionalImageProject project,
        ProfessionalImageVersion version, ProfessionalImageCanvas canvas)
    {
        foreach (var (pin, pinnedVersion) in RelatedPins(project, version))
            if (LoadCoverage(project, pin.Region, pinnedVersion.Canvas, canvas) is { } coverage)
                yield return coverage;
    }

    private IEnumerable<(ProfessionalImagePin Pin, ProfessionalImageVersion Version)> RelatedPins(ProfessionalImageProject project,
        ProfessionalImageVersion version)
    {
        var root = GetLineage(project, version)[0];
        var related = new Dictionary<string, ProfessionalImageVersion>(StringComparer.Ordinal) { [root.Id] = root };
        foreach (var item in project.Versions)
        {
            if (item.ParentId is not null && related.ContainsKey(item.ParentId)) related.Add(item.Id, item);
        }
        foreach (var pin in project.Pins)
        {
            if (related.TryGetValue(pin.VersionId, out var pinnedVersion)) yield return (pin, pinnedVersion);
        }
    }

    private AcceptedCoverage? AcceptedInCanvas(ProfessionalImageProject project, ProfessionalImageVersion version,
        ProfessionalImageCanvas canvas, ProfessionalImageRegion area)
    {
        if (LoadCoverage(project, version.AppliedRegion!, version.Canvas, canvas) is not { } coverage ||
            coverage.Region.Intersect(area) is null) return null;
        var pins = version.ProtectedRegions.Select(pin => LoadCoverage(project, pin, version.Canvas, canvas))
            .OfType<Coverage>().Where(pin => pin.Region.Intersect(area) is not null).ToArray();
        return new AcceptedCoverage(coverage, pins);
    }

    private Coverage? LoadCoverage(ProfessionalImageProject project, ProfessionalImageRegion region,
        ProfessionalImageCanvas from, ProfessionalImageCanvas to)
    {
        var mask = region.MaskSha256 is null ? null : ReadMask(project, region, from.Width, from.Height);
        return TranslateCoverage(new(region, mask), from, to);
    }

    private static Coverage? TranslateCoverage(Coverage coverage, ProfessionalImageCanvas from, ProfessionalImageCanvas to)
    {
        if (from == to) return coverage;
        var offsetX = from.X - to.X;
        var offsetY = from.Y - to.Y;
        var translated = coverage.Region.Translate(offsetX, offsetY).Intersect(to.Area);
        if (translated is null) return null;
        if (coverage.Mask is not { } mask) return new(translated, null);
        var rebased = LayerMask.Build(to.Width * to.Height, bits =>
        {
            for (var y = translated.Y; y < translated.Y + translated.Height; y++)
                for (var x = translated.X; x < translated.X + translated.Width; x++)
                    bits[y * to.Width + x] = mask[(y - offsetY) * from.Width + x - offsetX];
        });
        var bounds = rebased.Bounds(to.Width);
        return bounds.IsEmpty ? null : new(new(bounds.X, bounds.Y, bounds.Width, bounds.Height), rebased);
    }

    private static Coverage? IntersectCoverage(Coverage first, Coverage second, int width, int height)
    {
        if (first == second) return first;
        var bounds = first.Region.Intersect(second.Region);
        if (bounds is null) return null;
        if (first.Mask is null && second.Mask is null) return new(bounds, null);
        if (first.Mask is null && bounds == (second.Region with { MaskSha256 = null })) return second;
        if (second.Mask is null && bounds == (first.Region with { MaskSha256 = null })) return first;

        // Rectangle-only operations retain the inexpensive bounds path above.
        var left = first.Mask ?? LayerMask.Area(width, height, RectangleFor(first.Region));
        var right = second.Mask ?? LayerMask.Area(width, height, RectangleFor(second.Region));
        var mask = left.Intersect(right);
        var exact = mask.Bounds(width);
        return exact.IsEmpty ? null : new(new(exact.X, exact.Y, exact.Width, exact.Height), mask);
    }

    private ProfessionalImageRegion StoreCoverage(ProfessionalImageProject project, Coverage coverage, int width, int height) =>
        coverage.Mask is { } mask && coverage.Region.MaskSha256 is null
            ? SaveMask(project, width, height, mask) : coverage.Region;

    private IReadOnlyList<ProfessionalImageRegion> StoreProtection(ProfessionalImageProject project, Acceptance result, int width, int height)
    {
        if (result.Selection is not { } selection) return [];
        var recorded = new List<ProfessionalImageRegion>();
        foreach (var pin in result.Pins)
            if (IntersectCoverage(pin, selection, width, height) is { } protectedArea)
                recorded.Add(StoreCoverage(project, protectedArea, width, height));
        return recorded.AsReadOnly();
    }

    private static bool PreviouslyAccepted(int x, int index, AcceptedCoverage[] rows)
    {
        foreach (var row in rows)
        {
            if (row.Area.Contains(x, index) && !InRanges(x, index, row.Protected)) return true;
        }
        return false;
    }

    private static bool InRanges(int x, int index, Coverage[] ranges)
    {
        foreach (var range in ranges)
        {
            if (range.Contains(x, index)) return true;
        }
        return false;
    }

    private static byte[] ReadBitmapPixels(BitmapSource bitmap)
    {
        var source = bitmap.Format == PixelFormats.Bgra32
            ? bitmap : new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        var stride = checked(source.PixelWidth * 4);
        var pixels = new byte[checked(stride * source.PixelHeight)];
        source.CopyPixels(pixels, stride, 0);
        return pixels;
    }

    private static BitmapSource MakeBitmap(LayerSource raster) => MakeBitmap(raster.Width, raster.Height, raster.Pixels);

    private static BitmapSource MakeBitmap(int width, int height, byte[] pixels)
    {
        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        bitmap.Freeze();
        return bitmap;
    }

    private sealed record Acceptance(LayerSource Raster, ProfessionalImageCanvas Canvas, string? ParentId, Coverage? Selection,
        Coverage[] Pins, int ChangedPixels, int ProtectedPixels, int OverlapPixels, LayerSource? Overlay = null);
    private sealed record Coverage(ProfessionalImageRegion Region, LayerMask? Mask)
    {
        internal bool SpansRow(int y) => y >= Region.Y && y < Region.Y + Region.Height;
        internal bool Contains(int x, int index) => x >= Region.X && x < Region.X + Region.Width && (Mask is null || Mask[index]);
    }
    private readonly record struct CompositionLayout(ProfessionalImageCanvas Source, ProfessionalImageCanvas Preview, ProfessionalImageRegion Allowed);
    private readonly record struct AcceptedCoverage(Coverage Area, Coverage[] Protected);
}
