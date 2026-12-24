using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using Lopata.Updates;

namespace AIHub.Services.ProfessionalImages;

internal static class ProfessionalImageExport
{
    private static readonly string Version =
        typeof(ProfessionalImageExport).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ??
        "unknown";

    internal static void Write(ProfessionalImageStore store, ProfessionalImageProject project,
        ProfessionalImageVersion version, string destination, string? author,
        string scenario = ProfessionalImageExecutor.Scenario)
    {
        destination = ValidateDestination(project, destination);
        if (!Path.GetExtension(destination).Equals(".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ImageUtility.Error.Format");

        var exportedAt = DateTimeOffset.UtcNow;
        string creator = ImageGenerationMetadata.Author(author);
        var lineage = store.GetLineage(project, version).Select(step => new
        {
            step.Id, step.ParentId, step.CreatedAt, step.CandidateId, step.AppliedRegion, step.ProtectedRegions, step.PreferCandidate,
            step.OriginX, step.OriginY, step.Width, step.Height,
            AssetSha256 = step.Asset.Sha256,
            Model = step.Provenance is { } provenance ? new
            {
                provenance.Operation, provenance.ModelId, provenance.ModelRevision, provenance.Provider,
                provenance.EngineSet, provenance.EngineRevision, provenance.Seed,
                Components = IdeogramComponents(provenance),
                WithoutBackground = provenance.Parameters.GetValueOrDefault("withoutBackground") == "true",
                ReferenceSha256 = provenance.Parameters.Where(parameter =>
                    parameter.Key.StartsWith("referenceSha256/", StringComparison.Ordinal)).Select(parameter => parameter.Value)
            } : null
        }).ToArray();
        var fields = new Dictionary<string, string>
        {
            ["Software"] = "LOPATA",
            ["Author"] = creator,
            ["Creation Time"] = version.CreatedAt.ToString("O", CultureInfo.InvariantCulture),
            ["LOPATA_PRODUCER"] = "LOPATA " + Version,
            ["LOPATA"] = JsonSerializer.Serialize(new
            {
                Schema = 1, Program = "LOPATA", ProgramVersion = Version, Author = creator,
                Scenario = scenario, Operation = "export-png",
                CreatedAt = version.CreatedAt, ExportedAt = exportedAt, version.Width, version.Height,
                version.Id, Lineage = lineage,
                Layers = ProfessionalImageLayerTree.Entries(ProfessionalImageStore.LayersFor(version)).Select(entry => new
                {
                    entry.Layer.Id, entry.Parent, entry.Layer.Visible, entry.Layer.X, entry.Layer.Y,
                    AssetSha256 = entry.Layer.Asset?.Sha256, CoverageSha256 = entry.Layer.Replace?.MaskSha256,
                    VectorSha256 = entry.Layer.Vector?.Sha256
                }).ToArray()
            })
        };
        var staged = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(store.GetAssetPath(project, version), staged);
            PngMetadataWriter.Write(staged, fields);
            File.Move(staged, destination, overwrite: true);
        }
        finally { File.Delete(staged); }
    }

    internal static async Task WriteAsync(ProfessionalImageStore store, ProfessionalImageProject project,
        ProfessionalImageVersion version, string destination, string? author, ImageUtilityProcessor processor, CancellationToken token,
        string scenario = ProfessionalImageExecutor.Scenario)
    {
        destination = ValidateDestination(project, destination);
        var format = ImageUtilityFormats.Get(Path.GetExtension(destination).TrimStart('.'));
        if (format.Id == "png")
        {
            token.ThrowIfCancellationRequested();
            Write(store, project, version, destination, author, scenario);
            return;
        }
        var models = store.GetLineage(project, version).Where(step => step.Provenance is not null)
            .Select(step => step.Provenance!).Where(entry => !string.IsNullOrEmpty(entry.ModelId) && entry.Provider != "local")
            .SelectMany(entry => IdeogramComponents(entry).Prepend(
                new OutputModelUse(entry.ModelId, entry.ModelId, entry.ModelRevision ?? "", entry.Operation)))
            .Distinct().ToArray();
        var facts = new OutputProvenance
        {
            Scenario = scenario + "/export-" + format.Id,
            Author = ImageGenerationMetadata.Author(author),
            CreatedUtc = version.CreatedAt,
            ModelHistory = models.Length > 0 ? "recorded-project-history" : "not-applicable",
            Models = models
        };
        await processor.ExportComposedImageAsync(store.GetAssetPath(project, version), destination, format, facts, token);
    }

    private static IEnumerable<OutputModelUse> IdeogramComponents(ProfessionalImageProvenance provenance)
    {
        if (!IdeogramSession.Supports(provenance.ModelId)) yield break;
        // Only recorded component identities. The checkpoint also contains files and their hashes.
        foreach (var (id, revision) in provenance.Components)
            if (IdeogramSession.UsesArtifact(id) && !ImageGenerationCatalog.IsRuntimeArtifact(id) &&
                revision is { Length: 40 } && revision.All(Uri.IsHexDigit))
                yield return new(id, id, revision, "image-generation/component");
    }

    private static string ValidateDestination(ProfessionalImageProject project, string destination)
    {
        destination = Path.GetFullPath(destination);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.RootFolder));
        if (string.Equals(destination, root, StringComparison.OrdinalIgnoreCase) ||
            destination.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("ProfessionalImage.ExportOutsideProject");
        SafeUpdatePath.RejectLinks(destination);
        return destination;
    }
}
