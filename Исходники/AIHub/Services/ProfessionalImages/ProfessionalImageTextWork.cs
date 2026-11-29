using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.ImageLayers;
using Lopata.Updates;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageTextJob(string ProjectId, string ProjectFolder, string BasisId,
    ProfessionalImageRegion Bounds, string MaskHash, string Name, string Text, string Font, string Description,
    string ModelStyle, int Seed, string ModelRevision, string ProgramVersion, bool Curved);

internal sealed class ProfessionalImageTextWork(ProfessionalImageStore store)
{
    internal const string Kind = "image_generation.professional.text";

    internal BackgroundOperationState Capture(ProfessionalImageProject project, ProfessionalImageVersion basis,
        ProfessionalImageTextPixels mask, ProfessionalImageTextSpec spec, string modelStyle, string name, bool curved, string title,
        string? jobId = null)
    {
        var id = jobId ?? Guid.NewGuid().ToString("N");
        var folder = Folder(project.RootFolder, id);
        Directory.CreateDirectory(folder);
        var bytes = mask.Raster.Encode(mask.Raster.Frame, forModel: false);
        File.WriteAllBytes(Path.Combine(folder, "mask.png"), bytes);
        var input = new ProfessionalImageTextJob(project.Id, project.RootFolder, basis.Id, mask.Bounds,
            Convert.ToHexStringLower(SHA256.HashData(bytes)), name, spec.Text, spec.Font, spec.Style ?? "", modelStyle,
            RandomNumberGenerator.GetInt32(int.MaxValue), ProfessionalImageJoyType.ModelRevision,
            typeof(ProfessionalImageTextWork).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion, curved);
        return new() { Id = id, Kind = Kind, Project = project.RootFolder, Title = title, Input = JsonSerializer.SerializeToElement(input) };
    }

    internal Task<ProfessionalImageVersion> RunAsync(BackgroundOperationState state, CancellationToken token)
    {
        if (state.Kind != Kind || state.Input.Deserialize<ProfessionalImageTextJob>() is not { } job ||
            !string.Equals(job.ProjectFolder, state.Project, StringComparison.OrdinalIgnoreCase) ||
            job.Bounds is null || job.Description is not { Length: > 0 and <= ProfessionalImageTextRaster.MaxStyle } ||
            job.ModelStyle is not { Length: > 0 and <= ProfessionalImageTextRaster.MaxStyle } ||
            job.ModelRevision != ProfessionalImageJoyType.ModelRevision)
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        return ApplicationBackgroundOperations.RunAsync(Kind, state.Title, job.ProjectFolder, job,
            ct => ExecuteAsync(state.Id, job, ct), token, state);
    }

    private async Task<ProfessionalImageVersion> ExecuteAsync(string id, ProfessionalImageTextJob job, CancellationToken token)
    {
        var project = store.Open(job.ProjectFolder, makeCurrent: false);
        if (project.Id != job.ProjectId) throw new InvalidDataException("ProfessionalImages.InvalidProject");
        if (ProfessionalImageStore.TextJobResult(project, id) is { } existing) return existing;
        if (project.CurrentVersion is not { } basis || basis.Id != job.BasisId || !job.Bounds.Fits(basis.Width, basis.Height))
            throw new BackgroundOperationFailedException("ProfessionalImages.ProjectChanged");

        var folder = Folder(job.ProjectFolder, id);
        var maskPath = Path.Combine(folder, "mask.png");
        var input = Path.Combine(folder, "input.json");
        var output = Path.Combine(folder, "styled.png");
        foreach (var path in new[] { maskPath, input, output, Path.Combine(folder, "styled.tmp"), Path.Combine(folder, "huggingface") })
            SafeUpdatePath.RejectLinks(path);
        if (new FileInfo(maskPath).Length is <= 0 or > LayerSource.MaxInputBytes)
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        var bytes = await File.ReadAllBytesAsync(maskPath, token);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != job.MaskHash)
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        var mask = ProfessionalImageObjectLibrary.ReadRaster(maskPath, bytes);
        if (mask.Width != job.Bounds.Width || mask.Height != job.Bounds.Height)
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        await File.WriteAllBytesAsync(input, JsonSerializer.SerializeToUtf8Bytes(job), token);
        var components = await ProfessionalImageJoyType.RunAsync(folder, token);
        if (new FileInfo(output).Length is <= 0 or > LayerSource.MaxInputBytes)
            throw new InvalidDataException("ProfessionalImage.TextModelFailed");
        var generated = ProfessionalImageObjectLibrary.ReadRaster(output, await File.ReadAllBytesAsync(output, token)) with { Name = job.Name };
        if (generated.Width != mask.Width || generated.Height != mask.Height)
            throw new InvalidDataException("ProfessionalImage.TextModelFailed");
        for (var i = 3; i < mask.Pixels.Length; i += 4)
            if (generated.Pixels[i] != mask.Pixels[i]) throw new InvalidDataException("ProfessionalImage.TextModelFailed");
        token.ThrowIfCancellationRequested();
        var provenance = new ProfessionalImageProvenance("style-text", ProfessionalImageJoyType.ModelId, "joytype", job.Description)
        {
            ModelRevision = job.ModelRevision, Seed = job.Seed, Components = components,
            Parameters = new Dictionary<string, string>
            {
                ["jobId"] = id, ["text"] = job.Text, ["font"] = job.Font, ["curved"] = job.Curved ? "true" : "false",
                ["inputSha256"] = job.MaskHash, ["modelPrompt"] = job.ModelStyle
            }
        };
        return store.AddTextLayer(project, basis, new(generated, job.Bounds), provenance);
    }

    private static string Folder(string project, string id)
    {
        if (!Path.IsPathFullyQualified(project) || !Guid.TryParseExact(id, "N", out _))
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        var result = Path.Combine(project, "text-jobs", id);
        SafeUpdatePath.RejectLinks(result);
        return result;
    }
}
