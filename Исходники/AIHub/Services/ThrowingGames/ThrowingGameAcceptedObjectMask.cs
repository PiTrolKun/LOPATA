using System.IO;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Services.ThrowingGames;

internal static class ThrowingGameAcceptedObjectMask
{
    private const int SolidAlpha = 128;

    internal static byte[]? Read(ThrowingGameTerrainResult terrain, int[] modelSize, int[] modelCrop,
        CancellationToken token)
    {
        if (!Path.IsPathFullyQualified(terrain.SourcePath) || !Guid.TryParseExact(terrain.ProjectId, "N", out _))
            return null;

        var store = new ThrowingGameProjects();
        ThrowingGameProject project;
        try { project = store.Load(terrain.ProjectId); }
        catch (DirectoryNotFoundException) { return null; }

        if (!project.WorldSettings.RefineWithAi || store.GetWorldBasisPath(project) is not { } basis)
            return null;
        var source = project.WorldSettings.ExpandWorld ? store.GetExpandedWorldImagePath(project) ?? basis : basis;
        if (store.FindSceneRefinement(project, source) is not { CurrentVersion: { } version } refinement)
            return null;
        var refinementStore = new ProfessionalImageStore(refinement.RootFolder);
        if (!string.Equals(Path.GetFullPath(terrain.SourcePath), refinementStore.GetAssetPath(refinement, version),
                StringComparison.OrdinalIgnoreCase))
            return null;
        if (version.Width != terrain.Summary.SourceWidth || version.Height != terrain.Summary.SourceHeight)
            throw new InvalidDataException("ThrowingGames.Collision.Top.Unavailable");

        return Read(refinementStore, refinement, version, modelSize, modelCrop, token);
    }

    internal static byte[]? Read(ProfessionalImageStore store, ProfessionalImageProject project,
        ProfessionalImageVersion version, int[] modelSize, int[] modelCrop, CancellationToken token)
    {
        var authored = AcceptedOverlayIds(project, version, token);
        if (authored.Count == 0 || !VisibleAcceptedOverlay(ProfessionalImageStore.LayersFor(version), authored))
            return null;

        var x = MapSamples(modelCrop[0], modelCrop[2], modelSize[0], version.Width);
        var y = MapSamples(modelCrop[1], modelCrop[3], modelSize[1], version.Height);
        var coverage = new byte[x.Length * y.Length];
        var uncovered = new byte[coverage.Length];
        Array.Fill(uncovered, byte.MaxValue);

        // Compositing runs from the last layer to the first. The mask consumes visible opacity in reverse order.
        var layers = store.ReadMoveLayers(project, version).BackToFront.Reverse().ToArray();
        var lastAuthored = Array.FindLastIndex(layers, pixels => authored.Contains(pixels.Layer.Id));
        for (var i = 0; i <= lastAuthored; i++)
        {
            token.ThrowIfCancellationRequested();
            var layer = layers[i];
            if (layer.Content is not { } bounds) continue;
            var acceptedOverlay = layer.Replace is null && authored.Contains(layer.Layer.Id);
            var left = LowerBound(x, bounds.X);
            var right = LowerBound(x, bounds.X + bounds.Width);
            var top = LowerBound(y, bounds.Y);
            var bottom = LowerBound(y, bounds.Y + bounds.Height);
            for (var row = top; row < bottom; row++)
            {
                token.ThrowIfCancellationRequested();
                for (var col = left; col < right; col++)
                {
                    var index = row * x.Length + col;
                    if (uncovered[index] == 0 || !layer.Covers(x[col], y[row])) continue;
                    var alpha = layer.Replace is null ? layer.PixelAt(x[col], y[row])[3] : byte.MaxValue;
                    var opaque = (uncovered[index] * alpha + 127) / 255;
                    uncovered[index] -= (byte)opaque;
                    if (acceptedOverlay) coverage[index] += (byte)opaque;
                }
            }
        }

        var solid = false;
        for (var i = 0; i < coverage.Length; i++)
        {
            if ((i & 4095) == 0) token.ThrowIfCancellationRequested();
            coverage[i] = coverage[i] >= SolidAlpha ? (byte)1 : (byte)0;
            solid |= coverage[i] != 0;
        }

        return solid ? coverage : null;
    }

    private static HashSet<string> AcceptedOverlayIds(ProfessionalImageProject project, ProfessionalImageVersion version,
        CancellationToken token)
    {
        var authored = new HashSet<string>(StringComparer.Ordinal);
        var overlays = project.Candidates.Where(candidate => candidate.TransparentLayer)
            .Select(candidate => candidate.Id).ToHashSet(StringComparer.Ordinal);
        if (overlays.Count == 0) return authored;

        var versions = project.Versions.ToDictionary(item => item.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var current = version;
            seen.Add(current.Id) && current.ParentId is { } parentId && versions.TryGetValue(parentId, out var parent);
            current = parent)
        {
            token.ThrowIfCancellationRequested();
            if (current.CandidateId is not { } candidateId || !overlays.Contains(candidateId) || current.Layers is null)
                continue;

            // Accepting an overlay gives it a new ID. Movement or rotation preserves that ID and changes the asset.
            var oldIds = ProfessionalImageLayerTree.Entries(ProfessionalImageStore.LayersFor(parent))
                .Select(entry => entry.Layer.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var entry in ProfessionalImageLayerTree.Entries(current.Layers))
                if (entry.Layer.Asset is not null && entry.Layer.Replace is null && !oldIds.Contains(entry.Layer.Id))
                    authored.Add(entry.Layer.Id);
        }

        return authored;
    }

    private static bool VisibleAcceptedOverlay(IReadOnlyList<ProfessionalImageLayer> layers, HashSet<string> authored) =>
        layers.Any(layer => layer.Visible && (layer.Children is { } children
            ? VisibleAcceptedOverlay(children, authored) : layer.Replace is null && authored.Contains(layer.Id)));

    private static int[] MapSamples(int first, int last, int model, int source)
    {
        var map = new int[last - first];
        for (var i = 0; i < map.Length; i++)
            map[i] = (int)((2L * (first + i) + 1) * source / (2L * model));
        return map;
    }

    private static int LowerBound(int[] samples, int coordinate)
    {
        var low = 0;
        var high = samples.Length;
        while (low < high)
        {
            var middle = low + (high - low) / 2;
            if (samples[middle] < coordinate) low = middle + 1;
            else high = middle;
        }

        return low;
    }
}
