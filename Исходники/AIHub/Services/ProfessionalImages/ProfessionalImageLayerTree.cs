namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageLayer(
    string Id, string Name, ProfessionalImageAsset? Asset = null, int X = 0, int Y = 0,
    bool Visible = true, IReadOnlyList<ProfessionalImageLayer>? Children = null, ProfessionalImageRegion? Replace = null,
    ProfessionalImageVector? Vector = null)
{
    internal bool IsGroup => Children is not null;
}

internal enum ProfessionalImageLayerDrop { Before, Inside, After }

internal static class ProfessionalImageLayerTree
{
    internal const int MaximumDepth = 16;

    internal sealed record Entry(ProfessionalImageLayer Layer, string? Parent, int Depth);

    internal static IEnumerable<Entry> Entries(IReadOnlyList<ProfessionalImageLayer> layers,
        string? parent = null, int depth = 0)
    {
        foreach (var layer in layers)
        {
            yield return new(layer, parent, depth);
            if (layer.Children is { } children)
                foreach (var entry in Entries(children, layer.Id, depth + 1))
                    yield return entry;
        }
    }

    internal static bool CanGroup(IReadOnlyList<ProfessionalImageLayer> layers, IReadOnlySet<string> ids) =>
        ids.Count >= 2 && TrySelectSiblings(layers, ids, out _, out var selected) &&
        Entries(selected).Max(entry => entry.Depth) + Entries(layers).First(entry => entry.Layer.Id == selected[0].Id).Depth < MaximumDepth;

    internal static IReadOnlyList<ProfessionalImageLayer> Group(IReadOnlyList<ProfessionalImageLayer> layers,
        IReadOnlySet<string> ids, string groupId, string name)
    {
        if (!CanGroup(layers, ids) || !TrySelectSiblings(layers, ids, out var parent, out var selected)) return layers;
        return RewriteChildren(layers, parent, siblings =>
        {
            var first = siblings.IndexOf(selected[0]);
            var remaining = siblings.Where(layer => !ids.Contains(layer.Id)).ToList();
            remaining.Insert(first, new(groupId, name, Children: selected));
            return remaining.ToArray();
        });
    }

    internal static IReadOnlyList<ProfessionalImageLayer> Ungroup(IReadOnlyList<ProfessionalImageLayer> layers,
        IReadOnlySet<string> ids)
    {
        return layers.SelectMany(layer =>
        {
            if (layer.Children is not { } children) return new[] { layer };
            var updated = Ungroup(children, ids);
            if (!ids.Contains(layer.Id)) return [layer with { Children = updated }];
            return layer.Visible ? updated : updated.Select(child => child with { Visible = false }).ToArray();
        }).ToArray();
    }

    internal static IReadOnlyList<ProfessionalImageLayer> SetVisibility(IReadOnlyList<ProfessionalImageLayer> layers,
        IReadOnlySet<string> ids, bool visible) => layers.Select(layer =>
    {
        var updated = ids.Contains(layer.Id) ? layer with { Visible = visible } : layer;
        return layer.Children is { } children ? updated with { Children = SetVisibility(children, ids, visible) } : updated;
    }).ToArray();

    internal static IReadOnlyList<ProfessionalImageLayer> Move(IReadOnlyList<ProfessionalImageLayer> layers,
        IReadOnlySet<string> ids, string? targetId, ProfessionalImageLayerDrop drop)
    {
        if (!TrySelectSiblings(layers, ids, out var origin, out var selected)) return layers;
        if (targetId is not null && Entries(selected).Any(entry => entry.Layer.Id == targetId)) return layers;
        var target = targetId is null ? null : Entries(layers).FirstOrDefault(entry => entry.Layer.Id == targetId);
        if (targetId is not null && target is null || drop == ProfessionalImageLayerDrop.Inside && target?.Layer.IsGroup != true)
            return layers;

        var destination = drop == ProfessionalImageLayerDrop.Inside ? targetId : target?.Parent;
        var depth = target is null ? 0 : target.Depth + (drop == ProfessionalImageLayerDrop.Inside ? 1 : 0);
        if (depth + Entries(selected).Max(entry => entry.Depth) > MaximumDepth) return layers;

        var remaining = RewriteChildren(layers, origin, siblings => siblings.Where(layer => !ids.Contains(layer.Id)).ToArray());
        return RewriteChildren(remaining, destination, siblings =>
        {
            var updated = siblings.ToList();
            int index = drop == ProfessionalImageLayerDrop.Inside ? 0
                : target is null ? updated.Count : updated.FindIndex(layer => layer.Id == targetId);
            if (target is not null && drop == ProfessionalImageLayerDrop.After) index++;
            updated.InsertRange(index, selected);
            return updated.ToArray();
        });
    }

    internal static string? Adjacent(IReadOnlyList<ProfessionalImageLayer> layers, IReadOnlySet<string> ids, int direction)
    {
        if (!TrySelectSiblings(layers, ids, out var parent, out var selected)) return null;
        var siblings = parent is null ? layers : Entries(layers).First(entry => entry.Layer.Id == parent).Layer.Children!;
        int edge = siblings.IndexOf(direction < 0 ? selected[0] : selected[^1]) + direction;
        return edge >= 0 && edge < siblings.Count ? siblings[edge].Id : null;
    }

    private static bool TrySelectSiblings(IReadOnlyList<ProfessionalImageLayer> layers, IReadOnlySet<string> ids,
        out string? parent, out ProfessionalImageLayer[] selected)
    {
        var entries = Entries(layers).Where(entry => ids.Contains(entry.Layer.Id)).ToArray();
        var selectedParent = entries.FirstOrDefault()?.Parent;
        parent = selectedParent;
        selected = entries.Select(entry => entry.Layer).ToArray();
        return selected.Length > 0 && selected.Length == ids.Count && entries.All(entry => entry.Parent == selectedParent);
    }

    private static IReadOnlyList<ProfessionalImageLayer> RewriteChildren(IReadOnlyList<ProfessionalImageLayer> layers,
        string? parent, Func<IReadOnlyList<ProfessionalImageLayer>, IReadOnlyList<ProfessionalImageLayer>> change)
    {
        if (parent is null) return change(layers);
        return layers.Select(layer => layer.Children is not { } children ? layer : layer with
        {
            Children = layer.Id == parent ? change(children) : RewriteChildren(children, parent, change)
        }).ToArray();
    }

    private static int IndexOf(this IReadOnlyList<ProfessionalImageLayer> layers, ProfessionalImageLayer match)
    {
        for (var index = 0; index < layers.Count; index++)
            if (layers[index].Id == match.Id) return index;
        return -1;
    }
}
