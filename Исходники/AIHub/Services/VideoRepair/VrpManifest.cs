using System.IO;
using System.Text.Json;

namespace AIHub.Services.VideoRepair;

internal static class VrpManifest
{
    internal const int MaxBytes = 32 * 1024 * 1024;
    internal const int MaxFrames = 16_000_000;
    internal const string Invalid = "VideoRepair.InvalidProject";
    private static readonly JsonSerializerOptions Strict = new()
    {
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    internal static void Require(bool valid)
    {
        if (!valid) throw new InvalidDataException(Invalid);
    }

    internal static bool IsDigest(string value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigitLower);

    internal static void ValidateTimeMap(VrpProject project, double[] times)
    {
        if (project.FrameCount == 0)
        {
            Require(times.Length == 0 && project.SourceId.Length == 0);
            return;
        }
        Require(times.Length == project.FrameCount + 1 && times[0] == 0);
        for (var i = 1; i < times.Length; i++)
            Require(double.IsFinite(times[i]) && times[i] > times[i - 1]);
    }

    // The JSON record has no paths. References are opaque content hashes in this database.
    internal static VrpProject Read(byte[] data)
    {
        Require(data.Length is > 0 and <= MaxBytes);
        try
        {
            var p = JsonSerializer.Deserialize<VrpProject>(data, Strict) ?? throw new InvalidDataException(Invalid);
            var ids = new HashSet<string>();
            bool NewId(string id) => Guid.TryParseExact(id, "N", out var guid) && guid.ToString("N") == id && ids.Add(id);
            Require(NewId(p.Id) && p.Title.Length <= 1024 && p.Times.Length == 0);
            Require(p.SourceName.Length <= 255 && p.SourceName.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);
            Require(p.FrameCount is >= 0 and <= MaxFrames && p.Layers.Count <= 4096);
            if (p.SourceId.Length == 0)
                Require(p.FrameCount == 0 && p.Job is null);
            else
                Require(p.FrameCount > 0 && p.Width is > 0 and <= 65536 && p.Height is > 0 and <= 65536 && p.Fps > 0);

            foreach (var layer in p.Layers)
            {
                Require(NewId(layer.Id) && layer.Name.Length <= 1024);
                Require(p.FrameCount > 0 || layer.Variants.Count == 0);
                ValidateEdit(layer.Edit, p.FrameCount);
                foreach (var variant in layer.Variants)
                {
                    Require(NewId(variant.Id) && IsDigest(variant.VideoId));
                    ValidateEdit(variant.Edit, p.FrameCount);
                    ValidateModels(variant.ModelIds, variant.ModelRevisions, variant.ModelRoles);
                    ValidateLabel(variant.Model);
                    ValidateLabel(variant.Revision);
                }
                Require(layer.AcceptedId == "" || layer.Variants.Any(v => v.Id == layer.AcceptedId));
            }
            Require(p.SelectedLayerId == "" || p.Layers.Any(l => l.Id == p.SelectedLayerId));
            if (p.Job is { } job)
            {
                Require(NewId(job.Id) && p.Layers.Any(l => l.Id == job.LayerId));
                var variants = p.Layers.SelectMany(l => l.Variants).Select(v => v.Id).ToHashSet();
                foreach (var included in job.IncludedIds) Require(variants.Remove(included));
                Require(job.ContextStart >= 0 && job.ContextEnd >= job.ContextStart && job.ContextEnd <= p.FrameCount);
                ValidateLabel(job.Stage);
                ValidateEdit(job.Edit, p.FrameCount);
                ValidateModels(job.ModelIds, job.ModelRevisions, job.ModelRoles);
            }
            Require(Assets(p).All(IsDigest));
            return p;
        }
        catch (Exception ex) when (ex is JsonException or NullReferenceException or ArgumentNullException)
        {
            throw new InvalidDataException(Invalid, ex);
        }
    }

    private static void ValidateLabel(string label) =>
        Require(label.Length <= 1024 && !label.Any(char.IsControl) && !Path.IsPathFullyQualified(label));

    private static void ValidateModels(string[] ids, string[] revisions, string[] roles)
    {
        Require(ids.Length <= 256 && revisions.Length <= 256 && roles.Length <= 256);
        foreach (var id in ids) ValidateLabel(id);
        foreach (var revision in revisions) ValidateLabel(revision);
        foreach (var role in roles) ValidateLabel(role);
    }

    private static void ValidateEdit(VrpEdit edit, int frames)
    {
        var limit = Math.Max(1, frames);
        Require(edit.StartFrame >= 0 && edit.EndFrame > edit.StartFrame && edit.EndFrame <= limit);
        Require(edit.Seed >= 0 && edit.Method is "model" or "detail" or "surface");
        var seen = new HashSet<int>();
        foreach (var anchor in edit.Anchors)
        {
            Require(anchor.Frame >= 0 && anchor.Frame < limit && seen.Add(anchor.Frame));
            foreach (var stroke in anchor.Strokes)
            {
                Require(stroke.Tool is "brush" or "rect" or "lasso" or "point" or "polygon");
                Require(stroke.Radius is >= 0 and <= 1);
                foreach (var pt in stroke.Points)
                    Require(pt.X is >= 0 and <= 1 && pt.Y is >= 0 and <= 1);
            }
        }
    }

    internal static HashSet<string> Assets(VrpProject p, string? exceptVariant = null)
    {
        var assets = new HashSet<string> { p.SourceId };
        foreach (var layer in p.Layers)
        {
            assets.Add(layer.Edit.SampleId);
            foreach (var v in layer.Variants)
            {
                if (v.Id == exceptVariant) continue;
                assets.Add(v.VideoId);
                assets.Add(v.MaskId);
                assets.Add(v.Edit.SampleId);
            }
        }
        if (p.Job is { } j)
            assets.UnionWith([j.InputId, j.TrackId, j.RawId, j.ResultId, j.MaskId, j.Edit.SampleId]);
        assets.Remove("");
        return assets;
    }

    internal static string Provenance(VrpProject p)
    {
        var models = new HashSet<OutputModelUse>();
        void Record(string[] ids, string[] revisions, string[] roles)
        {
            for (var i = 0; i < ids.Length; i++)
                models.Add(new(ids[i], ids[i], revisions.ElementAtOrDefault(i) ?? "",
                    roles.ElementAtOrDefault(i) ?? "video-editing"));
        }
        foreach (var v in p.Layers.SelectMany(l => l.Variants))
        {
            if (v.Edit.Method != "surface" && v.ModelIds.Length == 0 && v.Model.Length > 0)
                models.Add(new(v.Model, v.Model, v.Revision, "video-editing"));
            Record(v.ModelIds, v.ModelRevisions, v.ModelRoles);
        }
        bool includeJob = p.Job is { RawId.Length: > 0, ModelIds.Length: > 0 };
        if (includeJob && p.Job is { } job) Record(job.ModelIds, job.ModelRevisions, job.ModelRoles);
        return new OutputProvenance
        {
            Scenario = "video_repair/project",
            CreatedUtc = p.CreatedUtc,
            ModelScope = includeJob ? "stored-variants-and-progress" : "stored-variants",
            ModelHistory = models.Count > 0 ? "recorded-edits; source-history-unknown" : "source-history-unknown",
            Models = models.ToArray()
        }.Json();
    }
}
