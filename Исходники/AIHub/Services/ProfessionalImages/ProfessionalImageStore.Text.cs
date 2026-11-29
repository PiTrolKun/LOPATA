using System.IO;
using System.Text.Json;
using System.Windows;
using AIHub.Services.ImageLayers;
using Lopata.Updates;
using Point = System.Windows.Point;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageTextDraft(string Text, string? Font, double Size, string? Description);

internal sealed record ProfessionalImageTextAttempt(string Id, string BasisId, ProfessionalImageTextDraft Settings,
    Rect Placement, Point[]? Path, bool Smooth);

internal sealed partial class ProfessionalImageStore
{
    private static string TextDraftPath(ProfessionalImageProject project)
    {
        var path = Path.Combine(project.RootFolder, "text-draft.json");
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    internal void SaveTextDraft(ProfessionalImageProject project, ProfessionalImageTextAttempt draft)
    {
        lock (project.Gate)
            WriteAtomically(TextDraftPath(project), JsonSerializer.SerializeToUtf8Bytes(draft, Json));
    }

    internal ProfessionalImageTextAttempt? LoadTextDraft(ProfessionalImageProject project)
    {
        lock (project.Gate) return ReadTextDraft(project) is { } draft && TextJobResult(project, draft.Id) is null ? draft : null;
    }

    private static ProfessionalImageTextAttempt? ReadTextDraft(ProfessionalImageProject project)
    {
        try
        {
            var path = TextDraftPath(project);
            if (!File.Exists(path) || new FileInfo(path).Length > 1024 * 1024) return null;
            using var stream = File.OpenRead(path);
            var draft = JsonSerializer.Deserialize<ProfessionalImageTextAttempt>(stream, Json);
            if (draft is null || !Guid.TryParseExact(draft.Id, "N", out _) ||
                !Guid.TryParseExact(draft.BasisId, "N", out _) ||
                draft.Settings is not { Text.Length: > 0 and <= ProfessionalImageTextRaster.MaxCharacters,
                    Size: >= 8 and <= 512, Description.Length: > 0 and <= ProfessionalImageTextRaster.MaxStyle } ||
                draft.Placement is { IsEmpty: true } || draft.Placement.Width <= 0 || draft.Placement.Height <= 0 ||
                draft.Path is { Length: < 2 or > 4096 })
                return null;
            return draft;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    internal void ClearTextDraft(ProfessionalImageProject project, string jobId)
    {
        lock (project.Gate)
        {
            if (ReadTextDraft(project)?.Id != jobId) return;
            try { File.Delete(TextDraftPath(project)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                OwnedProcessRegistry.Log("text_draft_cleanup_failed", "ProfessionalImage", detail: error.GetType().Name);
            }
        }
    }

    internal ProfessionalImageVersion EnsureTextCanvas(ProfessionalImageProject project, int width, int height, string name)
    {
        lock (project.Gate)
        {
            if (project.CurrentVersion is { } version) return version;
            if (width < 1 || height < 1 || (long)width * height > LayerSource.MaxPixels)
                throw new InvalidDataException("ProfessionalImages.InvalidRegion");
            var blank = new LayerSource(name, [], width, height, new byte[checked(width * height * 4)]);
            var canvas = new ProfessionalImageVersion(NewId(), null, name, DateTimeOffset.UtcNow, WriteAsset(project, blank))
            {
                Layers = []
            };
            Commit(project, project.Document with { CurrentVersionId = canvas.Id, Versions = Append(project.Versions, canvas) });
            return canvas;
        }
    }

    internal static ProfessionalImageVersion? TextJobResult(ProfessionalImageProject project, string id) =>
        project.Versions.FirstOrDefault(version => version.Provenance is { Operation: "style-text" } p &&
            p.Parameters.GetValueOrDefault("jobId") == id);

    internal ProfessionalImageVersion AddTextLayer(ProfessionalImageProject project, ProfessionalImageVersion basis,
        ProfessionalImageTextPixels text, ProfessionalImageProvenance provenance)
    {
        lock (project.Gate)
        {
            var current = RequireCurrent(project);
            if (current.Id != basis.Id) throw new InvalidDataException("ProfessionalImages.ProjectChanged");
            var (raster, bounds) = text;
            if (bounds.Width != raster.Width || bounds.Height != raster.Height || !bounds.Fits(basis.Width, basis.Height))
                throw new InvalidDataException("ProfessionalImages.InvalidRegion");
            foreach (var pin in ActivePins(project, basis))
            {
                if (bounds.Intersect(pin.Region) is not { } overlap) continue;
                var mask = ReadMask(project, pin.Region, basis.Width, basis.Height);
                for (var y = overlap.Y; y < overlap.Y + overlap.Height; y++)
                    for (var x = overlap.X; x < overlap.X + overlap.Width; x++)
                        if (mask[y * basis.Width + x]) raster.Pixels.AsSpan(((y - bounds.Y) * raster.Width + x - bounds.X) * 4, 4).Clear();
            }
            if (!raster.VisibleMask(CancellationToken.None).Any) throw new InvalidDataException("ProfessionalImage.TextBlocked");
            var layer = new ProfessionalImageLayer(NewId(), raster.Name, WriteAsset(project, raster),
                basis.OriginX + bounds.X, basis.OriginY + bounds.Y);
            return SaveLayerLayout(project, basis, [layer, .. LayersFor(basis)], basis.Canvas, Snapshot(provenance));
        }
    }
}
