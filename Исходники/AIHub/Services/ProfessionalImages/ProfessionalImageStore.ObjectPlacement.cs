using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using Lopata.Updates;

namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    internal LayerMask? ObjectPlacementProtection(ProfessionalImageProject project, ProfessionalImageVersion version)
    {
        lock (project.Gate)
        {
            var areas = PinsInCanvas(project, version, version.Canvas).ToList();
            if (project.Appearance is { } appearance &&
                GetLineage(project, version).FirstOrDefault(step => step.Id == appearance.VersionId) is { } anchor &&
                LoadCoverage(project, appearance.Region, anchor.Canvas, version.Canvas) is { } protectedAppearance)
                areas.Add(protectedAppearance);

            LayerMask? protection = null;
            foreach (var area in areas)
            {
                var mask = area.Mask ?? LayerMask.Area(version.Width, version.Height, RectangleFor(area.Region));
                protection = protection is null ? mask : protection.Union(mask);
            }
            return protection;
        }
    }

    internal ProfessionalImageVersion ApplyObjectPlacement(ProfessionalImageProject project, ProfessionalImageVersion version,
        ProfessionalImageObjectPlacement placement, ProfessionalImageRegion selection, ProfessionalImageRegion target,
        string name, string? selectionModel, string? selectionRevision)
    {
        lock (project.Gate)
        {
            var current = RequireCurrent(project);
            if (current.Id != version.Id) throw new InvalidDataException("ProfessionalImage.MoveObjectStale");
            var original = ReadAsset(project, current.Asset);
            var move = new ProfessionalImageMove(selection, target, name, selectionModel, selectionRevision);
            var provenance = new ProfessionalImageProvenance("move-object", selectionModel ?? "lopata-image-transform", "local", "")
            {
                ModelRevision = selectionRevision
            };
            return CommitObjectMove(project, current, move, NewId(), original, placement.Compose(target), provenance, default);
        }
    }

    internal ProfessionalImageVersion? FindRestoredObjectMove(ProfessionalImageProject project, ProfessionalImageVersion source,
        ProfessionalImageMove move, string jobId)
    {
        ValidateObjectMove(source, move, jobId);
        lock (project.Gate)
        {
            var existing = project.Versions.FirstOrDefault(version => version.Id == jobId);
            if (existing is null) return null;
            if (existing.ParentId != source.Id || existing.Name != move.VersionName ||
                existing.Provenance is not { Operation: "move-object" } provenance ||
                provenance.Parameters.GetValueOrDefault("backgroundRestored") != "true" ||
                ObjectMoveParameters(source, move).Any(entry => provenance.Parameters.GetValueOrDefault(entry.Key) != entry.Value))
                throw new InvalidDataException("ProfessionalImage.MoveObjectInvalid");
            _ = CheckedAssetPath(project, existing.Asset);
            return existing;
        }
    }

    internal string CreateObjectRestoreInput(ProfessionalImageProject project, ProfessionalImageVersion source,
        ProfessionalImageMove move, string jobId, CancellationToken token)
    {
        ValidateObjectMove(source, move, jobId);
        lock (project.Gate)
        {
            token.ThrowIfCancellationRequested();
            source = FindVersion(project, source.Id);
            if (project.CurrentVersionId != source.Id && FindRestoredObjectMove(project, source, move, jobId) is null)
                throw new InvalidDataException("ProfessionalImage.MoveObjectStale");
            var original = ReadAsset(project, source.Asset);
            var mask = ReadMask(project, move.Selection, source.Width, source.Height);
            var protection = ObjectPlacementProtection(project, source);
            var placement = ProfessionalImageObjectPlacement.Prepare(MakeBitmap(original), mask, protection);
            if (protection is not null) _ = placement.Compose(move.Target, angle: move.Angle);
            var pixels = MemoryMarshal.Cast<byte, uint>(original.Pixels.AsSpan());
            var marker = RestorationMarker(pixels, mask, source.Width, source.Height, move.Selection);
            for (var y = move.Selection.Y; y < move.Selection.Y + move.Selection.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                for (var x = move.Selection.X; x < move.Selection.X + move.Selection.Width; x++)
                {
                    var index = y * source.Width + x;
                    if (mask[index]) pixels[index] = marker;
                }
            }
            token.ThrowIfCancellationRequested();
            return CheckedAssetPath(project, WriteAsset(project, original));
        }
    }

    internal ProfessionalImageVersion PublishRestoredObjectMove(ProfessionalImageProject project, ProfessionalImageVersion source,
        ProfessionalImageMove move, string jobId, string normalizedResultPath, ProfessionalImageProvenance provenance,
        CancellationToken token)
    {
        lock (project.Gate)
        {
            token.ThrowIfCancellationRequested();
            source = FindVersion(project, source.Id);
            if (FindRestoredObjectMove(project, source, move, jobId) is { } existing) return existing;
            if (project.CurrentVersionId != source.Id) throw new InvalidDataException("ProfessionalImage.MoveObjectStale");
            var path = Path.GetFullPath(normalizedResultPath, project.RootFolder);
            var relative = Path.GetRelativePath(project.RootFolder, path);
            if (Path.IsPathFullyQualified(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new InvalidDataException("ProfessionalImage.MoveObjectInvalid");
            SafeUpdatePath.RejectLinks(path);
            var generated = ReadRaster(path);
            if (generated.Width != source.Width || generated.Height != source.Height)
                throw new InvalidDataException("ProfessionalImage.MoveObjectFillFailed");

            var original = ReadAsset(project, source.Asset);
            var mask = ReadMask(project, move.Selection, source.Width, source.Height);
            ValidateRestoredBackground(original, generated, mask, move.Selection, token);
            var placement = ProfessionalImageObjectPlacement.Prepare(MakeBitmap(original), mask, ObjectPlacementProtection(project, source));
            var rendered = placement.Compose(move.Target, MakeBitmap(generated), move.Angle);
            var parameters = provenance.Parameters.ToDictionary(entry => entry.Key, entry => entry.Value);
            parameters["backgroundRestored"] = "true";
            return CommitObjectMove(project, source, move, jobId, original, rendered,
                provenance with { Operation = "move-object", Parameters = parameters }, token);
        }
    }

    private ProfessionalImageVersion CommitObjectMove(ProfessionalImageProject project, ProfessionalImageVersion source,
        ProfessionalImageMove move, string jobId, LayerSource original, BitmapSource rendered,
        ProfessionalImageProvenance provenance, CancellationToken token)
    {
        if (rendered.PixelWidth != original.Width || rendered.PixelHeight != original.Height)
            throw new InvalidDataException("ProfessionalImage.MoveObjectInvalid");

        var pixels = ReadBitmapPixels(rendered);
        var changed = LayerMask.Build(original.Width * original.Height, bits =>
        {
            var before = MemoryMarshal.Cast<byte, uint>(original.Pixels.AsSpan());
            var after = MemoryMarshal.Cast<byte, uint>(pixels.AsSpan());
            for (var y = 0; y < original.Height; y++)
            {
                token.ThrowIfCancellationRequested();
                var end = (y + 1) * original.Width;
                for (var index = y * original.Width; index < end; index++)
                    if (before[index] != after[index]) bits[index] = true;
            }
        });
        if (!changed.Any) throw new InvalidDataException("ProfessionalImages.NoChanges");
        if (ObjectPlacementProtection(project, source) is { } protectedPixels && changed.Meets(protectedPixels))
            throw new InvalidDataException("ProfessionalImage.MoveObjectProtected");

        var parameters = provenance.Parameters.ToDictionary(entry => entry.Key, entry => entry.Value);
        foreach (var entry in ObjectMoveParameters(source, move)) parameters[entry.Key] = entry.Value;
        provenance = Snapshot(provenance with { Parameters = parameters });
        token.ThrowIfCancellationRequested();
        var asset = WriteAsset(project, original with { Name = move.VersionName, Pixels = pixels });
        var applied = SaveMask(project, source.Width, source.Height, changed);
        var next = new ProfessionalImageVersion(jobId, source.Id, move.VersionName, DateTimeOffset.UtcNow, asset,
            AppliedRegion: applied, Provenance: provenance, ChangedPixels: changed.Count)
        {
            OriginX = source.OriginX,
            OriginY = source.OriginY,
            Layers = [new(NewId(), move.VersionName, asset, source.OriginX, source.OriginY, Replace: applied), .. LayersFor(source)]
        };
        token.ThrowIfCancellationRequested();
        Commit(project, project.Document with { CurrentVersionId = next.Id, Versions = Append(project.Versions, next) });
        return next;
    }

    private static void ValidateObjectMove(ProfessionalImageVersion source, ProfessionalImageMove move, string jobId)
    {
        if (!Guid.TryParseExact(jobId, "N", out _) || move.Selection is null || move.Target is null ||
            string.IsNullOrWhiteSpace(move.VersionName) || !move.Selection.Fits(source.Width, source.Height) ||
            move.Target.MaskSha256 is not null || !move.Target.Fits(source.Width, source.Height) ||
            !double.IsFinite(move.Angle) || Math.Abs(move.Angle) > 180 ||
            move.Angle == 0 && move.Target == (move.Selection with { MaskSha256 = null }))
            throw new InvalidDataException("ProfessionalImage.MoveObjectInvalid");
    }

    private static Dictionary<string, string> ObjectMoveParameters(ProfessionalImageVersion source, ProfessionalImageMove move)
    {
        var parameters = new Dictionary<string, string>
        {
            ["sourceVersionId"] = source.Id,
            ["sourceAssetSha256"] = source.Asset.Sha256,
            ["sourceBounds"] = RegionText(move.Selection),
            ["targetBounds"] = RegionText(move.Target),
            ["selectionSha256"] = move.Selection.MaskSha256 ?? "",
            ["objectSelectionModelId"] = move.SelectionModelId ?? "",
            ["objectSelectionModelRevision"] = move.SelectionModelRevision ?? ""
        };
        if (move.Angle != 0) parameters["rotationDegrees"] = move.Angle.ToString(CultureInfo.InvariantCulture);
        return parameters;

        static string RegionText(ProfessionalImageRegion region) => string.Create(CultureInfo.InvariantCulture,
            $"{region.X},{region.Y},{region.Width},{region.Height}");
    }

    private static void ValidateRestoredBackground(LayerSource original, LayerSource generated, LayerMask mask,
        ProfessionalImageRegion selection, CancellationToken token)
    {
        var before = MemoryMarshal.Cast<byte, uint>(original.Pixels.AsSpan());
        var after = MemoryMarshal.Cast<byte, uint>(generated.Pixels.AsSpan());
        var marker = RestorationMarker(before, mask, original.Width, original.Height, selection);
        var unchanged = true;
        var selected = 0;
        var marked = 0;
        for (var y = selection.Y; y < selection.Y + selection.Height; y++)
        {
            token.ThrowIfCancellationRequested();
            for (var x = selection.X; x < selection.X + selection.Width; x++)
            {
                var index = y * original.Width + x;
                if (!mask[index]) continue;
                var pixel = after[index];
                if (pixel >> 24 != 255) throw new InvalidDataException("ProfessionalImage.MoveObjectFillFailed");
                unchanged &= pixel == before[index];
                selected++;
                if (NearRestorationMarker(pixel, marker)) marked++;
            }
        }
        if (unchanged || marked * 10 >= selected * 9)
            throw new InvalidDataException("ProfessionalImage.MoveObjectFillFailed");
    }

    private static uint RestorationMarker(ReadOnlySpan<uint> pixels, LayerMask mask, int width, int height,
        ProfessionalImageRegion selection)
    {
        const uint magenta = 0xFFFF00FF;
        const uint cyan = 0xFF00FFFF;
        const int margin = 8;
        var nearbyMagenta = 0;
        var nearbyCyan = 0;
        for (var y = Math.Max(0, selection.Y - margin); y < Math.Min(height, selection.Y + selection.Height + margin); y++)
        {
            for (var x = Math.Max(0, selection.X - margin); x < Math.Min(width, selection.X + selection.Width + margin); x++)
            {
                var index = y * width + x;
                if (mask[index]) continue;
                var pixel = pixels[index];
                if (NearRestorationMarker(pixel, magenta)) nearbyMagenta++;
                else if (NearRestorationMarker(pixel, cyan)) nearbyCyan++;
            }
        }
        return nearbyMagenta > nearbyCyan ? cyan : magenta;
    }

    private static bool NearRestorationMarker(uint pixel, uint marker) =>
        pixel >> 24 == 255 && (pixel & 0xFF) >= 223 &&
        Math.Abs((int)(pixel >> 8 & 0xFF) - (int)(marker >> 8 & 0xFF)) <= 32 &&
        Math.Abs((int)(pixel >> 16 & 0xFF) - (int)(marker >> 16 & 0xFF)) <= 32;
}
