using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows.Media.Imaging;
using AIHub.Models;
using AIHub.Services.ImageLayers;
using Lopata.Updates;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalObjectInput(string ProjectId, string ProjectFolder, string? BaseVersionId,
    string? CandidateId, int X, int Y, int Width, int Height, string SourceHash);

internal sealed record ProfessionalObjectResult(ProfessionalObjectInput Input, ProfessionalImageRegion[] Options,
    string ModelId, string ModelRevision);

internal sealed class ProfessionalObjectWork(ProfessionalImageStore store,
    Func<LayerSource, int, int, CancellationToken, Task<LayerMask[]>>? predict = null)
{
    internal const string Kind = "image_generation.professional.selection";

    internal BackgroundOperationState Capture(ProfessionalImageProject project, BitmapSource bitmap, string? candidateId,
        int x, int y, string title)
    {
        if (x < 0 || y < 0 || x >= bitmap.PixelWidth || y >= bitmap.PixelHeight ||
            (long)bitmap.PixelWidth * bitmap.PixelHeight > LayerSource.MaxPixels)
            throw new InvalidDataException("ProfessionalImage.NeedRegion");
        string id = Guid.NewGuid().ToString("N");
        var folder = Folder(project.RootFolder, id);
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "source.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            encoder.Save(file);
        using var source = File.OpenRead(path);
        var input = new ProfessionalObjectInput(project.Id, project.RootFolder, project.CurrentVersionId,
            candidateId, x, y, bitmap.PixelWidth, bitmap.PixelHeight, Convert.ToHexStringLower(SHA256.HashData(source)));
        return new()
        {
            Id = id, Kind = Kind, Project = project.RootFolder, Title = title,
            Input = JsonSerializer.SerializeToElement(input)
        };
    }

    internal Task<ProfessionalObjectResult> RunAsync(BackgroundOperationState state, CancellationToken token)
    {
        var input = ReadInput(state);
        return ApplicationBackgroundOperations.RunAsync(Kind, state.Title, state.Project, input,
            ct => ExecuteAsync(state.Id, input, ct), token, state);
    }

    internal async Task RestoreAsync(BackgroundOperationState state, CancellationToken token)
    {
        using var audit = ComponentAudit.CaptureOperation();
        var input = ReadInput(state);
        if (TryReadResult(input.ProjectFolder, state.Id) is null &&
            !await LayerSamPoints.PrepareAsync(false, null, token))
            throw new BackgroundOperationWaitingException("ProfessionalImage.SamComponents");
        await RunAsync(state, token);
    }

    internal ProfessionalObjectResult? OpenResult(string folder, string id)
    {
        var result = TryReadResult(folder, id);
        if (result is null) return null;
        if (!string.Equals(result.Input.ProjectFolder, folder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        return result;
    }

    private async Task<ProfessionalObjectResult> ExecuteAsync(string id, ProfessionalObjectInput input, CancellationToken token)
    {
        if (TryReadResult(input.ProjectFolder, id) is { } previous && previous.Input == input) return previous;
        var project = store.Open(input.ProjectFolder, makeCurrent: false);
        if (project.Id != input.ProjectId ||
            input.BaseVersionId is { } baseId && !project.Versions.Any(version => version.Id == baseId) ||
            input.CandidateId is { } candidateId && !project.Candidates.Any(candidate => candidate.Id == candidateId))
            throw new InvalidDataException("ProfessionalImages.InvalidProject");

        var path = Path.Combine(Folder(input.ProjectFolder, id), "source.png");
        SafeUpdatePath.RejectLinks(path);
        if (new FileInfo(path).Length > LayerSource.MaxInputBytes)
            throw new InvalidDataException("ImageLayers.InvalidImage");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (!Convert.ToHexStringLower(SHA256.HashData(bytes)).Equals(input.SourceHash, StringComparison.Ordinal))
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        var source = LayerSource.Load(path, bytes);
        if (source.Width != input.Width || source.Height != input.Height || input.X < 0 || input.Y < 0 ||
            input.X >= source.Width || input.Y >= source.Height)
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        var model = LayerSamPoints.Model;
        var visible = source.VisibleMask(token);
        var pixel = input.Y * source.Width + input.X;
        var masks = visible[pixel] ? await (predict ?? LayerSamPoints.RunAsync)(source, input.X, input.Y, token) : [];
        var options = masks.Where(mask => mask.Length == source.Width * source.Height && mask[pixel])
            .Select(mask => mask.Intersect(visible)).Where(mask => mask.Any)
            .DistinctBy(mask => mask.Key)
            .Select(mask => store.SaveMask(project, source.Width, source.Height, mask)).ToArray();
        var result = new ProfessionalObjectResult(input, options, model.Id, model.Revision);
        token.ThrowIfCancellationRequested();
        var target = Path.Combine(Folder(input.ProjectFolder, id), "result.json");
        var staged = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(staged, JsonSerializer.SerializeToUtf8Bytes(result));
            File.Move(staged, target, overwrite: true);
        }
        finally { File.Delete(staged); }
        File.Delete(path);
        return result;
    }

    private static ProfessionalObjectInput ReadInput(BackgroundOperationState state)
    {
        if (state.Kind != Kind || state.Input.Deserialize<ProfessionalObjectInput>() is not { } input ||
            !string.Equals(state.Project, input.ProjectFolder, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        _ = Folder(input.ProjectFolder, state.Id);
        return input;
    }

    private static ProfessionalObjectResult? TryReadResult(string project, string id)
    {
        var path = Path.Combine(Folder(project, id), "result.json");
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 64 * 1024) throw new InvalidDataException("ProfessionalImages.InvalidProject");
        using var input = File.OpenRead(path);
        return JsonSerializer.Deserialize<ProfessionalObjectResult>(input)
            ?? throw new InvalidDataException("ProfessionalImages.InvalidProject");
    }

    private static string Folder(string project, string id)
    {
        if (!Path.IsPathFullyQualified(project) || !Guid.TryParseExact(id, "N", out _))
            throw new InvalidDataException("ProfessionalImages.InvalidProject");
        var folder = Path.Combine(project, "selection", id);
        SafeUpdatePath.RejectLinks(folder);
        return folder;
    }
}
