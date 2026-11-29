using System.IO;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageLayerPixels(ProfessionalImageLayer Layer, LayerSource Raster,
    LayerMask? Replace, ProfessionalImageRegion Position, ProfessionalImageRegion? Content)
{
    internal bool Covers(int x, int y)
    {
        if (Content is not { } bounds || x < bounds.X || y < bounds.Y ||
            x >= bounds.X + bounds.Width || y >= bounds.Y + bounds.Height) return false;
        var index = (y - Position.Y) * Raster.Width + x - Position.X;
        return Replace is { } mask ? mask[index] : Raster.Pixels[index * 4 + 3] > 0;
    }

    internal ReadOnlySpan<byte> PixelAt(int x, int y) =>
        Raster.Pixels.AsSpan(((y - Position.Y) * Raster.Width + x - Position.X) * 4, 4);
}

internal sealed class ProfessionalImageLayerMovement(ProfessionalImageVersion version, ProfessionalImageLayerPixels[] layers)
{
    internal IReadOnlyList<ProfessionalImageLayer> Roots { get; } = ProfessionalImageStore.LayersFor(version);
    private readonly Dictionary<string, string> _groupTargets = ProfessionalImageStore.LayersFor(version)
        .Where(layer => layer.IsGroup)
        .SelectMany(group => ProfessionalImageLayerTree.Entries([group]).Select(entry => (entry.Layer.Id, Target: group.Id)))
        .ToDictionary(entry => entry.Id, entry => entry.Target, StringComparer.Ordinal);

    internal ProfessionalImageVersion Version { get; } = version;
    internal ProfessionalImageLayerPixels? DefaultTarget => layers.FirstOrDefault(IsMovable);
    internal IEnumerable<ProfessionalImageLayerPixels> MovableLayers => layers.Where(IsMovable);

    internal ProfessionalImageLayerPixels? Pick(int x, int y, int radius, string? selectedId, bool includeWhole = false)
    {
        var movable = layers.Where(layer => includeWhole ? layer.Content is not null : IsMovable(layer));
        return movable.FirstOrDefault(layer => layer.Layer.Id == selectedId && layer.Covers(x, y))
            ?? movable.FirstOrDefault(layer => layer.Covers(x, y))
            ?? FindNearby();

        ProfessionalImageLayerPixels? FindNearby()
        {
            var best = radius * radius + 1;
            ProfessionalImageLayerPixels? result = null;
            foreach (var layer in movable)
            {
                var bounds = layer.Content!;
                var right = Math.Min(x + radius, bounds.X + bounds.Width - 1);
                var bottom = Math.Min(y + radius, bounds.Y + bounds.Height - 1);
                for (var row = Math.Max(y - radius, bounds.Y); row <= bottom; row++)
                    for (var col = Math.Max(x - radius, bounds.X); col <= right; col++)
                    {
                        var dx = col - x;
                        var dy = row - y;
                        var distance = dx * dx + dy * dy;
                        if (distance >= best || !layer.Covers(col, row)) continue;
                        best = distance;
                        result = layer;
                    }
            }
            return result;
        }
    }

    internal ProfessionalImageLayerPixels? Selected(string? id, bool includeWhole = false) =>
        layers.FirstOrDefault(layer => layer.Layer.Id == id && (includeWhole ? layer.Content is not null : IsMovable(layer)));

    internal string CanvasTarget(string id) => _groupTargets.GetValueOrDefault(id, id);

    internal HashSet<string> CanvasTargets(IEnumerable<string> ids) =>
        ids.Select(CanvasTarget).ToHashSet(StringComparer.Ordinal);

    internal ProfessionalImageLayerPixels[] SelectedLayers(IReadOnlySet<string> ids, bool includeWhole = false)
    {
        var targets = CanvasTargets(ids);
        return layers.Where(layer => targets.Contains(CanvasTarget(layer.Layer.Id)) && layer.Content is not null &&
            (includeWhole || _groupTargets.ContainsKey(layer.Layer.Id) || IsMovable(layer))).ToArray();
    }

    internal ProfessionalImageRegion[] TargetBounds(IEnumerable<ProfessionalImageLayerPixels> selection) =>
        selection.GroupBy(layer => CanvasTarget(layer.Layer.Id), StringComparer.Ordinal).Select(group => Enclose(group)!).ToArray();

    internal static ProfessionalImageRegion? Enclose(IEnumerable<ProfessionalImageLayerPixels> selection)
    {
        var bounds = selection.Select(layer => layer.Content!).ToArray();
        if (bounds.Length == 0) return null;
        var left = bounds.Min(box => box.X);
        var top = bounds.Min(box => box.Y);
        return new(left, top, bounds.Max(box => box.X + box.Width) - left, bounds.Max(box => box.Y + box.Height) - top);
    }

    internal static ProfessionalImageLayerPixels Translate(ProfessionalImageLayerPixels layer, int dx, int dy)
    {
        var target = layer.Position with { X = layer.Position.X + dx, Y = layer.Position.Y + dy };
        return layer with { Position = target, Content = target };
    }

    internal ProfessionalImageLayerPixels? FirstVisible => layers.FirstOrDefault(layer => layer.Content is not null);

    internal IEnumerable<ProfessionalImageLayerPixels> BackToFront => layers.Reverse();

    private bool IsMovable(ProfessionalImageLayerPixels layer) => layer.Content is { } bounds &&
        (bounds.Width < Version.Width || bounds.Height < Version.Height);

    internal static ProfessionalImageLayerPixels Trim(ProfessionalImageLayerPixels layer)
    {
        var bounds = layer.Content!;
        if (bounds == layer.Position) return layer;
        var width = bounds.Width;
        var height = bounds.Height;
        var x = bounds.X - layer.Position.X;
        var y = bounds.Y - layer.Position.Y;
        var pixels = new byte[checked(width * height * 4)];
        for (var row = 0; row < height; row++)
            layer.Raster.Pixels.AsSpan(((row + y) * layer.Raster.Width + x) * 4, width * 4)
                .CopyTo(pixels.AsSpan(row * width * 4));
        var replace = layer.Replace is { } mask ? LayerMask.Build(width * height, bits =>
        {
            for (var row = 0; row < height; row++)
                for (var col = 0; col < width; col++)
                    bits[row * width + col] = mask[(row + y) * layer.Raster.Width + col + x];
        }) : null;
        return layer with { Position = bounds, Raster = new(layer.Raster.Name, [], width, height, pixels), Replace = replace };
    }
}

internal sealed partial class ProfessionalImageStore
{
    internal ProfessionalImageLayerPixels[] ReadGeometryLayers(ProfessionalImageProject project,
        ProfessionalImageLayerMovement movement, IReadOnlyList<ProfessionalImageLayerPixels> visible)
    {
        var selected = visible.ToDictionary(layer => layer.Layer.Id, StringComparer.Ordinal);
        var groups = movement.CanvasTargets(selected.Keys);
        groups.ExceptWith(selected.Keys);
        if (groups.Count == 0) return visible.Select(ProfessionalImageLayerMovement.Trim).ToArray();
        foreach (var leaf in ProfessionalImageLayerTree.Entries(movement.Roots.Where(root => groups.Contains(root.Id)).ToArray())
            .Select(entry => entry.Layer).Where(layer => !layer.IsGroup && !selected.ContainsKey(layer.Id)))
        {
            var loaded = ReadMoveLayer(project, movement.Version, leaf);
            if (loaded.Content is not null) selected.Add(leaf.Id, loaded);
        }
        return selected.Values.Select(ProfessionalImageLayerMovement.Trim).ToArray();
    }

    internal ProfessionalImageLayerMovement ReadMoveLayers(ProfessionalImageProject project, ProfessionalImageVersion version)
    {
        return new(version, ReadVisible(LayersFor(version)).ToArray());

        IEnumerable<ProfessionalImageLayerPixels> ReadVisible(IReadOnlyList<ProfessionalImageLayer> layers)
        {
            foreach (var layer in layers)
            {
                if (!layer.Visible) continue;
                if (layer.Children is { } children)
                {
                    foreach (var child in ReadVisible(children)) yield return child;
                    continue;
                }
                yield return ReadMoveLayer(project, version, layer);
            }
        }
    }

    private ProfessionalImageLayerPixels ReadMoveLayer(ProfessionalImageProject project, ProfessionalImageVersion version,
        ProfessionalImageLayer layer)
    {
        var asset = layer.Asset!;
        var raster = ReadAsset(project, asset);
        var replace = layer.Replace is { } region ? ReadMask(project, region, asset.Width, asset.Height) : null;
        var position = new ProfessionalImageRegion(layer.X - version.OriginX, layer.Y - version.OriginY, asset.Width, asset.Height);
        var bounds = replace?.Bounds(asset.Width) ?? LayerMask.Build(asset.Width * asset.Height, bits =>
        {
            for (var i = 0; i < bits.Length; i++) bits[i] = raster.Pixels[i * 4 + 3] != 0;
        }).Bounds(asset.Width);
        var content = bounds.IsEmpty ? null : new ProfessionalImageRegion(position.X + bounds.X, position.Y + bounds.Y,
            bounds.Width, bounds.Height);
        return new(layer, raster, replace, position, content);
    }

    internal static BitmapSource PreviewLayerMove(ProfessionalImageLayerMovement movement,
        ProfessionalImageLayerPixels moving, ProfessionalImageRegion target) =>
        PreviewLayers(movement, [moving with { Position = target }]);

    internal static BitmapSource PreviewLayers(ProfessionalImageLayerMovement movement, IReadOnlyList<ProfessionalImageLayerPixels> edited)
    {
        var version = movement.Version;
        var pixels = new byte[checked(version.Width * version.Height * 4)];
        var replacements = edited.ToDictionary(layer => layer.Layer.Id, StringComparer.Ordinal);
        foreach (var layer in movement.BackToFront)
        {
            var input = replacements.GetValueOrDefault(layer.Layer.Id, layer);
            DrawLayer(pixels, version.Width, input.Raster, input.Position.X, input.Position.Y, input.Replace);
        }
        return MakeBitmap(version.Width, version.Height, pixels);
    }

    internal ProfessionalImageVersion MoveLayerPixels(ProfessionalImageProject project, ProfessionalImageVersion source,
        ProfessionalImageLayerPixels moving, ProfessionalImageRegion target) =>
        CommitLayerTransform(project, source, moving, moving with { Position = target, Content = target });

    internal ProfessionalImageVersion CommitLayerTransform(ProfessionalImageProject project, ProfessionalImageVersion source,
        ProfessionalImageLayerPixels before, ProfessionalImageLayerPixels edited, bool localWarp = false) =>
        CommitLayerEdits(project, source, [(before, edited)], localWarp);

    internal ProfessionalImageVersion CommitLayerTransforms(ProfessionalImageProject project, ProfessionalImageVersion source,
        IReadOnlyList<ProfessionalImageLayerPixels> before, IReadOnlyList<ProfessionalImageLayerPixels> edited)
    {
        if (before.Count != edited.Count) throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        return CommitLayerEdits(project, source, before.Zip(edited).ToArray(), localWarp: false);
    }

    internal ProfessionalImageVersion MoveLayers(ProfessionalImageProject project, ProfessionalImageVersion source,
        IReadOnlyList<ProfessionalImageLayerPixels> layers, int dx, int dy) =>
        CommitLayerEdits(project, source, layers.Select(layer => (layer, ProfessionalImageLayerMovement.Translate(layer, dx, dy))).ToArray(),
            localWarp: false);

    private ProfessionalImageVersion CommitLayerEdits(ProfessionalImageProject project, ProfessionalImageVersion source,
        IReadOnlyList<(ProfessionalImageLayerPixels Before, ProfessionalImageLayerPixels Edited)> edits, bool localWarp)
    {
        lock (project.Gate)
        {
            var current = RequireCurrent(project);
            if (current.Id != source.Id) throw new InvalidDataException("ProfessionalImages.ProjectChanged");
            var changed = new List<(ProfessionalImageLayerPixels Before, ProfessionalImageLayerPixels Edited)>();
            foreach (var (before, edited) in edits)
            {
                var target = edited.Position;
                if (!target.Fits(current.Width, current.Height) || before.Layer.Id != edited.Layer.Id ||
                    target.Width != edited.Raster.Width || target.Height != edited.Raster.Height)
                    throw new InvalidDataException("ProfessionalImages.InvalidRegion");
                if (before.Position == target && ReferenceEquals(before.Raster.Pixels, edited.Raster.Pixels) &&
                    ReferenceEquals(before.Replace, edited.Replace)) continue;
                if (edited.Replace is { Any: false }) throw new InvalidDataException("ProfessionalImages.NoChanges");
                changed.Add((before, edited));
            }
            if (changed.Count == 0) return current;
            foreach (var pin in ActivePins(project, current))
            {
                var mask = ReadMask(project, pin.Region, current.Width, current.Height);
                foreach (var (before, edited) in changed)
                    if (TouchesPin(before.Position, before, edited) ||
                        before.Position != edited.Position && TouchesPin(edited.Position, before, edited))
                        throw new InvalidDataException("ProfessionalImage.MoveLayerPinned");

                bool TouchesPin(ProfessionalImageRegion position, ProfessionalImageLayerPixels before, ProfessionalImageLayerPixels edited)
                {
                    if (pin.Region.Intersect(position) is not { } overlap) return false;
                    for (var y = overlap.Y; y < overlap.Y + overlap.Height; y++)
                        for (var x = overlap.X; x < overlap.X + overlap.Width; x++)
                        {
                            if (!mask[y * current.Width + x]) continue;
                            var had = before.Covers(x, y);
                            var has = edited.Covers(x, y);
                            if (localWarp ? had != has || had && !before.PixelAt(x, y).SequenceEqual(edited.PixelAt(x, y)) : had || has)
                                return true;
                        }
                    return false;
                }
            }
            var leaves = changed.ToDictionary(change => change.Edited.Layer.Id, change => SaveLeaf(change.Edited), StringComparer.Ordinal);
            var provenance = localWarp ? WarpProvenance(project, current, changed[0].Before.Layer) : null;
            return SaveLayerLayout(project, current, ReplaceLeaf(LayersFor(current)), current.Canvas, provenance);

            ProfessionalImageLayer[] ReplaceLeaf(IReadOnlyList<ProfessionalImageLayer> layers) =>
                layers.Select(layer => leaves.TryGetValue(layer.Id, out var leaf) ? leaf : layer.Children is { } children
                    ? layer with { Children = ReplaceLeaf(children) } : layer).ToArray();

            ProfessionalImageLayer SaveLeaf(ProfessionalImageLayerPixels edited)
            {
                var target = edited.Position;
                return edited.Layer with
                {
                    X = current.OriginX + target.X,
                    Y = current.OriginY + target.Y,
                    Asset = WriteAsset(project, edited.Raster),
                    Replace = edited.Replace is { } replace ? SaveMask(project, target.Width, target.Height, replace) : null
                };
            }
        }
    }
}
