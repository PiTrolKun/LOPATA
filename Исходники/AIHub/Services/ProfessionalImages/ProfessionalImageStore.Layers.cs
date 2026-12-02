using System.IO;
using System.Runtime.InteropServices;
using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    internal static IReadOnlyList<ProfessionalImageLayer> LayersFor(ProfessionalImageVersion version) =>
        version.Layers ?? [new(version.Id, version.Name, version.Asset, version.OriginX, version.OriginY)];

    internal ProfessionalImageVersion ImportLayer(ProfessionalImageProject project, string path, bool keepCanvas = false) =>
        ImportLayer(project, ReadRaster(path), keepCanvas);

    internal ProfessionalImageVersion ImportLayer(ProfessionalImageProject project, LayerSource source, bool keepCanvas = false)
    {
        lock (project.Gate)
        {
            if (project.CurrentVersion is not { } current) return Import(project, source);
            if (keepCanvas && (source.Width > current.Width || source.Height > current.Height))
            {
                var target = FitImportedLayer(source.Width, source.Height, current.Canvas);
                source = ProfessionalImageTransform.Rasterize(source, null, target, 0, current.Width, current.Height).Raster;
            }
            var layer = new ProfessionalImageLayer(NewId(), source.Name, WriteAsset(project, source), current.OriginX, current.OriginY);
            var canvas = current.Canvas.Include(new(current.OriginX, current.OriginY, source.Width, source.Height));
            return SaveLayerLayout(project, current, [layer, .. LayersFor(current)], canvas);
        }
    }

    private static ProfessionalImageRegion FitImportedLayer(int width, int height, ProfessionalImageCanvas canvas)
    {
        var scale = Math.Min(1d, Math.Min(canvas.Width / (double)width, canvas.Height / (double)height));
        return new(0, 0, Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    internal ProfessionalImageVersion KeepSelectionWithoutBackground(ProfessionalImageProject project,
        ProfessionalImageVersion source, ProfessionalImageRegion region, string name)
    {
        lock (project.Gate)
        {
            var current = RequireCurrent(project);
            if (source.Id != current.Id) throw new InvalidDataException("ProfessionalImages.ProjectChanged");
            var raster = ReadAsset(project, current.Asset);
            var keep = ReadMask(project, region, current.Width, current.Height);
            var pixels = MemoryMarshal.Cast<byte, uint>(raster.Pixels.AsSpan());
            for (int i = 0; i < pixels.Length; i++)
                if (!keep[i]) pixels[i] = 0;
            var asset = WriteAsset(project, raster);
            var hidden = LayersFor(current).Select(layer => layer with { Visible = false });
            return SaveLayerLayout(project, current,
                [new(NewId(), name, asset, current.OriginX, current.OriginY), .. hidden], current.Canvas);
        }
    }

    internal ProfessionalImageVersion PaintPixels(ProfessionalImageProject project, ProfessionalImageVersion source,
        LayerMask stroke, ProfessionalImageRegion? restriction, uint bgra, string name)
    {
        lock (project.Gate)
        {
            var current = RequireCurrent(project);
            if (source.Id != current.Id) throw new InvalidDataException("ProfessionalImages.ProjectChanged");
            if (bgra >> 24 == 0) return current;
            if (restriction is not null) stroke = stroke.Intersect(ReadMask(project, restriction, current.Width, current.Height));
            foreach (var pin in ActivePins(project, current))
                stroke = stroke.Difference(ReadMask(project, pin.Region, current.Width, current.Height));
            if (!stroke.Any) return current;
            var pixels = new byte[checked(current.Width * current.Height * 4)];
            var drawn = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            for (int i = 0; i < drawn.Length; i++)
                if (stroke[i]) drawn[i] = bgra;
            var asset = WriteAsset(project, new(name, [], current.Width, current.Height, pixels));
            return SaveLayerLayout(project, current,
                [new(NewId(), name, asset, current.OriginX, current.OriginY), .. LayersFor(current)], current.Canvas);
        }
    }

    internal ProfessionalImageVersion ChangeLayers(ProfessionalImageProject project,
        Func<IReadOnlyList<ProfessionalImageLayer>, IReadOnlyList<ProfessionalImageLayer>> change)
    {
        lock (project.Gate)
        {
            var current = RequireCurrent(project);
            var layers = LayersFor(current);
            var updated = change(layers);
            return ReferenceEquals(updated, layers) || LayoutSignature(updated).SequenceEqual(LayoutSignature(layers))
                ? current : SaveLayerLayout(project, current, updated, current.Canvas);
        }
    }

    private static IEnumerable<(string Id, string? Parent, bool Visible)> LayoutSignature(IReadOnlyList<ProfessionalImageLayer> layers) =>
        ProfessionalImageLayerTree.Entries(layers).Select(entry => (entry.Layer.Id, entry.Parent, entry.Layer.Visible));

    private ProfessionalImageVersion SaveLayerLayout(ProfessionalImageProject project, ProfessionalImageVersion current,
        IReadOnlyList<ProfessionalImageLayer> layers, ProfessionalImageCanvas canvas, ProfessionalImageProvenance? provenance = null)
    {
        ValidateLayers(layers, canvas);
        var asset = WriteAsset(project, RenderLayers(project, layers, canvas, current.Name));
        var version = new ProfessionalImageVersion(NewId(), current.Id, current.Name, DateTimeOffset.UtcNow, asset, Provenance: provenance)
        {
            OriginX = canvas.X, OriginY = canvas.Y, Layers = layers
        };
        Commit(project, project.Document with { CurrentVersionId = version.Id, Versions = Append(project.Versions, version) });
        return version;
    }

    private LayerSource RenderLayers(ProfessionalImageProject project, IReadOnlyList<ProfessionalImageLayer> layers,
        ProfessionalImageCanvas canvas, string name)
    {
        var pixels = new byte[checked(canvas.Width * canvas.Height * 4)];
        DrawLayers(layers);
        return new(name, [], canvas.Width, canvas.Height, pixels);

        void DrawLayers(IReadOnlyList<ProfessionalImageLayer> siblings)
        {
            for (int i = siblings.Count - 1; i >= 0; i--)
            {
                var layer = siblings[i];
                if (!layer.Visible) continue;
                if (layer.Children is { } children)
                {
                    DrawLayers(children);
                    continue;
                }
                var asset = layer.Asset!;
                var raster = ReadAsset(project, asset);
                var x = layer.X - canvas.X;
                var y = layer.Y - canvas.Y;
                var mask = layer.Replace is { } replace ? ReadMask(project, replace, asset.Width, asset.Height) : null;
                DrawLayer(pixels, canvas.Width, raster, x, y, mask);
            }
        }
    }

    private static void DrawLayer(byte[] destination, int destinationWidth, LayerSource raster, int x, int y, LayerMask? replace = null)
    {
        for (int row = 0; row < raster.Height; row++)
        {
            int sourceIndex = row * raster.Width;
            int destinationIndex = (row + y) * destinationWidth + x;
            for (int col = 0; col < raster.Width; col++, sourceIndex++, destinationIndex++)
            {
                var source = raster.Pixels.AsSpan(sourceIndex * 4, 4);
                var target = destination.AsSpan(destinationIndex * 4, 4);
                if (replace is null) ProfessionalImageObjectPlacement.Blend(source, target);
                else if (replace[sourceIndex]) source.CopyTo(target);
            }
        }
    }

    private IReadOnlyList<ProfessionalImageLayer> BuildAcceptanceLayers(ProfessionalImageProject project,
        ProfessionalImageVersion parent, ProfessionalImageCandidate candidate, Acceptance result, ProfessionalImageAsset composite)
    {
        var layers = LayersFor(parent);
        var name = candidate.Provenance.Parameters.GetValueOrDefault("originalPrompt", candidate.Provenance.Prompt).Trim();
        if (name.Length > 72) name = name[..72].TrimEnd() + "…";
        name = string.IsNullOrWhiteSpace(name) ? candidate.Name : name.ReplaceLineEndings(" ");
        if (result.Overlay is { } overlay)
        {
            var overlayAsset = WriteAsset(project, overlay);
            return [new(NewId(), name, overlayAsset, result.Canvas.X, result.Canvas.Y), .. layers];
        }
        var before = PlaceRaster(ReadAsset(project, parent.Asset), parent.Canvas, result.Canvas);
        var difference = LayerMask.Build(result.Raster.Width * result.Raster.Height, bits =>
        {
            var original = MemoryMarshal.Cast<byte, uint>(before.Pixels.AsSpan());
            var edited = MemoryMarshal.Cast<byte, uint>(result.Raster.Pixels.AsSpan());
            for (int i = 0; i < edited.Length; i++) bits[i] = edited[i] != original[i];
        });
        if (!difference.Any) return layers;
        var mask = SaveMask(project, result.Raster.Width, result.Raster.Height, difference);
        return [new(NewId(), name, composite, result.Canvas.X, result.Canvas.Y, Replace: mask), .. layers];
    }

    private static void ValidateLayers(IReadOnlyList<ProfessionalImageLayer>? layers, ProfessionalImageCanvas canvas)
    {
        if (layers is null) return;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        ValidateChildren(layers, 0);

        void ValidateChildren(IReadOnlyList<ProfessionalImageLayer> siblings, int depth)
        {
            foreach (var layer in siblings)
            {
                if (layer is null || depth > ProfessionalImageLayerTree.MaximumDepth || !Guid.TryParseExact(layer.Id, "N", out _) ||
                    !ids.Add(layer.Id) || string.IsNullOrWhiteSpace(layer.Name))
                    throw new InvalidDataException("ProfessionalImages.InvalidProject");
                if (layer.Children is { } children)
                {
                    if (layer.Asset is not null || layer.Replace is not null || layer.Vector is not null)
                        throw new InvalidDataException("ProfessionalImages.InvalidProject");
                    ValidateChildren(children, depth + 1);
                    continue;
                }
                ValidateAsset(layer.Asset);
                if (layer.Vector is { } vector && (!vector.IsValid || layer.Replace is not null))
                    throw new InvalidDataException("ProfessionalImages.InvalidProject");
                if (!canvas.Contains(new(layer.X, layer.Y, layer.Asset!.Width, layer.Asset.Height)))
                    throw new InvalidDataException("ProfessionalImages.InvalidProject");
                ValidateSelection(layer.Asset, layer.Replace);
            }
        }
    }

    private static IReadOnlyList<ProfessionalImageLayer>? SnapshotLayers(IReadOnlyList<ProfessionalImageLayer>? layers) =>
        layers is null ? null : Array.AsReadOnly(layers.Select(layer => layer with { Children = SnapshotLayers(layer.Children) }).ToArray());
}
