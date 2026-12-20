using System.IO;

namespace AIHub.Services.VideoRepair;

internal sealed partial class VideoRepairSession
{
    internal async Task ExportAsync(string destination, int first, int end, CancellationToken token)
    {
        var p = Project;
        var ids = Included(p);
        var results = p.Layers.SelectMany(l => l.Variants).Where(v => ids.Contains(v.Id)
            && v.Edit.EndFrame>first && v.Edit.StartFrame<end).ToArray();
        var facts = new OutputProvenance
        {
            Scenario = "video-repair/export", CreatedUtc = p.CreatedUtc,
            Models = results.SelectMany(v => v.ModelIds.Select((id,i) =>
                new OutputModelUse(id,id,v.ModelRevisions.ElementAtOrDefault(i) ?? "", v.ModelRoles.ElementAtOrDefault(i) ?? "video editing"))).Distinct().ToArray(),
            ModelHistory = "recorded-project; imported-history-unknown"
        };
        var metadata = new Dictionary<string,string>
        {
            ["encoded_by"] = "LOPATA " + facts.ProgramVersion, ["LOPATA_VIDEO"] = facts.Json(),
            ["creation_time"] = facts.ExportedUtc.ToString("O")
        };
        var folder = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        var file = Path.Combine(folder,Guid.NewGuid().ToString("N")+".mp4");
        var silent = Temp(".mp4");
        try
        {
            await RunMediaAsync(new { Op = "export", Source, p.Width,p.Height,p.Fps,p.Times,
                First = first, Stop = end, Layers = await Patches(ids,token), Dest = file,
                Silent = silent, Metadata = metadata, media.Ffmpeg,media.Ffprobe },token,"Exporting");
            token.ThrowIfCancellationRequested();
            File.Move(file,destination,false);
        }
        finally
        {
            File.Delete(silent); File.Delete(file);
        }
    }
}
