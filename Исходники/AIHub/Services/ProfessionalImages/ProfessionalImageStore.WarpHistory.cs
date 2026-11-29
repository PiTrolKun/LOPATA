namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    internal ProfessionalImageLayerPixels? ReadWarpBaseline(ProfessionalImageProject project, ProfessionalImageVersion version,
        ProfessionalImageLayer leaf)
    {
        if (FindWarpBaseline(project, version, leaf) is not { } baseline) return null;
        var pixels = ReadMoveLayer(project, version, baseline.Layer);
        if (!pixels.Position.Fits(version.Width, version.Height)) return null;
        return ProfessionalImageTransform.PadForWarp(pixels, version.Width, version.Height);
    }

    private ProfessionalImageProvenance WarpProvenance(ProfessionalImageProject project, ProfessionalImageVersion current,
        ProfessionalImageLayer leaf) => Snapshot(new("layer-warp", "local-warp", "local", "")
    {
        Parameters = new Dictionary<string, string>
        {
            ["layerId"] = leaf.Id,
            ["baselineVersionId"] = FindWarpBaseline(project, current, leaf)?.VersionId ?? current.Id
        }
    });

    private (string VersionId, ProfessionalImageLayer Layer)? FindWarpBaseline(ProfessionalImageProject project,
        ProfessionalImageVersion version, ProfessionalImageLayer leaf)
    {
        var lineage = GetLineage(project, version);
        for (var index = lineage.Count - 1; index >= 0; index--)
        {
            var step = lineage[index];
            var current = FindLeaf(step, leaf.Id);
            if (current is null || current.Asset != leaf.Asset || current.Replace != leaf.Replace ||
                current.X != leaf.X || current.Y != leaf.Y) break;
            if (step.Provenance is not { Operation: "layer-warp" } provenance ||
                provenance.Parameters.GetValueOrDefault("layerId") != leaf.Id) continue;
            var baselineId = provenance.Parameters.GetValueOrDefault("baselineVersionId");
            var baseline = lineage.Take(index).FirstOrDefault(item => item.Id == baselineId);
            if (baseline is not null && FindLeaf(baseline, leaf.Id) is { } original)
                return (baseline.Id, original);
            break;
        }
        return null;

        static ProfessionalImageLayer? FindLeaf(ProfessionalImageVersion item, string id) =>
            ProfessionalImageLayerTree.Entries(LayersFor(item)).FirstOrDefault(entry => entry.Layer.Id == id && !entry.Layer.IsGroup)?.Layer;
    }
}
