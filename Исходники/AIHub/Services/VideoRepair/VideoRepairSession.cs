using System.IO;
using System.Text.Json;

namespace AIHub.Services.VideoRepair;

internal sealed partial class VideoRepairSession : IDisposable
{
    internal const string Kind = "video-repair.generate";
    internal VrpStore Store { get; }
    internal VrpProject Project => Store.Project;
    internal string Source { get; private set; } = "";
    internal string Strip { get; }
    internal string Folder { get; }
    private readonly VideoRepairComponents components;
    private readonly VideoRepairMedia media;
    internal Action<string, int, int>? Progress { get; set; }
    internal Action<string>? Log { get; set; }
    internal void Trace(string message) => Log?.Invoke(message);
    internal string Temp(string suffix) => Path.Combine(Folder, Guid.NewGuid().ToString("N") + suffix);

    internal VideoRepairSession(VrpStore store, VideoRepairComponents components, VideoRepairMedia media)
    {
        Store = store;
        this.components = components;
        this.media = media;
        Folder = ManagedWorkStorage.Current.Job("VideoRepair", Guid.NewGuid().ToString("N"), true);
        Directory.CreateDirectory(Folder);
        Strip = Temp(".jpg");
    }

    private Task<string> PutAsync(string file, CancellationToken token) =>
        Task.Run(() => Store.AddFile(file, token), token);
    internal Task<string> GetAsync(string id, CancellationToken token) =>
        Task.Run(() => Store.Extract(id, Folder, token), token);

    private async Task RunMediaAsync(object request, CancellationToken token, string? stage = null)
    {
        string json = Temp(".json");
        try
        {
            await using (var stream = File.Create(json))
                await JsonSerializer.SerializeAsync(stream, request, request.GetType(), cancellationToken: token);
            await media.RunAsync("media.py", json, line =>
            {
                if (line.StartsWith("VRP ", StringComparison.Ordinal))
                {
                    if (stage != null && line.Split(' ') is [_,var n,var d]
                        && int.TryParse(n,out var i) && int.TryParse(d,out var total)) Progress?.Invoke(stage,i,total);
                }
                else Trace(line);
            }, token);
        }
        finally { File.Delete(json); }
    }

    internal sealed record Info(int Width,int Height,double Fps,double[] Times,int Audio);
    internal async Task LoadSourceAsync(string? input, CancellationToken token)
    {
        var p = Project;
        var id = input == null ? p.SourceId : await PutAsync(input,token);
        var ranges=p.Layers.Select(l=>l.Edit.EndFrame).ToArray();
        try
        {
            var extracted = await GetAsync(id,token);
            var report = Temp(".json");
            await RunMediaAsync(new { Op = "inspect", Source = extracted, Dest = report, Strip },token);
            var info = JsonSerializer.Deserialize<Info>(await File.ReadAllBytesAsync(report,token));
            if (info == null || info.Times.Length < 2) throw new InvalidDataException("VideoRepair.Timestamps");
            if (input != null)
            {
                p.SourceId = id; p.SourceName = Path.GetFileName(input);
                p.Width = info.Width; p.Height = info.Height; p.Fps = info.Fps;
                p.Times = info.Times; p.FrameCount = p.Times.Length - 1;
                foreach (var l in p.Layers) l.Edit.EndFrame = SuggestedEnd(0);
                await Store.SaveAsync();
            }
            else if (p.Width != info.Width || p.Height != info.Height || !p.Times.SequenceEqual(info.Times))
                throw new InvalidDataException("VideoRepair.Timestamps");
            Source = extracted;
        }
        catch
        {
            if (input!=null)
            {
                p.SourceId=p.SourceName="";
                p.Width=p.Height=p.FrameCount=0; p.Fps=0; p.Times=[];
                for (int i=0;i<ranges.Length;i++) p.Layers[i].Edit.EndFrame=ranges[i];
                try { await Task.Run(()=>Store.AbandonImport(id)); }
                catch (Exception ex) { Trace(ex.Message); }
            }
            throw;
        }
    }

    internal int Index(double seconds)
    {
        int i = Array.BinarySearch(Project.Times, seconds + 0.000001);
        return Math.Clamp(i >= 0 ? i : ~i-1, 0, Project.FrameCount-1);
    }
    internal int SuggestedEnd(int first) => Math.Min(Project.FrameCount,
        Math.Max(first+1,Index(Project.Times[first]+5.125)+1));

    internal static string[] Included(VrpProject p) => p.Layers.Where(l => l.Enabled && l.AcceptedId != "")
        .Select(l => l.AcceptedId).ToArray();

    private sealed record Patch(int Start,int End,string Video,string Mask);
    private async Task<Patch[]> Patches(string[] included, CancellationToken token)
    {
        var variants = Project.Layers.SelectMany(l => l.Variants).ToDictionary(v => v.Id);
        var result = new List<Patch>();
        foreach (var id in included)
        {
            if (!variants.TryGetValue(id, out var item)) throw new InvalidDataException("VideoRepair.InvalidProject");
            result.Add(new(item.Edit.StartFrame,item.Edit.EndFrame,
                await GetAsync(item.VideoId,token), await GetAsync(item.MaskId,token)));
        }
        return result.ToArray();
    }

    internal async Task<string?> PreviewAsync(VrpLayer? layer, VrpVariant? candidate, CancellationToken token)
    {
        var ids = Project.Layers.Select(l => layer == l && candidate != null ? candidate.Id :
            l.Enabled ? l.AcceptedId : "").Where(id => id.Length > 0).ToArray();
        if (ids.Length == 0) return null;
        var dest = Temp(".frames");
        var p = Project;
        await RunMediaAsync(new { Op = "preview",Source,p.Width,p.Height,p.Times,
            Layers = await Patches(ids,token), Dest = dest },token);
        return dest;
    }

    internal async Task<string> ProxyAsync(CancellationToken token)
    {
        var dest = Temp(".mp4");
        await RunMediaAsync(new { Op = "proxy", Source, Dest = dest, media.Ffmpeg },token);
        return dest;
    }

    internal async Task<string> SampleAsync(int frame, double[] crop, CancellationToken token)
    {
        var dest = Temp(".png");
        await RunMediaAsync(new { Op = "sample",Source,Project.Times,Layers = await Patches(Included(Project),token),
            First = frame,Crop = crop,Dest = dest },token);
        return await PutAsync(dest,token);
    }

    internal async Task<(string Path,int[] Doubt)> TrackAsync(VrpEdit edit, CancellationToken token)
    {
        var dest = Temp(".frames");
        var report = Temp(".json");
        var p = Project;
        await RunMediaAsync(new { Op = "track",Source,p.Width,p.Height,p.Times,
            Layers = await Patches(Included(p),token), Edit = edit, Cache = Path.Combine(Folder,"contour"),
            First = edit.StartFrame, Stop = edit.EndFrame, Dest = dest, Report = report },token,"Tracking");
        return (dest, JsonSerializer.Deserialize<int[]>(await File.ReadAllBytesAsync(report,token)) ?? []);
    }

    public void Dispose()
    {
        Store.Dispose();
        // This session owns a fresh, GUID-named cache. Never follow a user-provided directory.
        try
        {
            if (!Guid.TryParseExact(Path.GetFileName(Folder),"N",out _) ||
                File.GetAttributes(Folder).HasFlag(FileAttributes.ReparsePoint)) return;
            foreach (var job in Directory.EnumerateDirectories(Folder,"*.job"))
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(job),"N",out _) &&
                    !File.GetAttributes(job).HasFlag(FileAttributes.ReparsePoint)) Directory.Delete(job,true);
            foreach (string file in Directory.EnumerateFiles(Folder)) File.Delete(file);
            Directory.Delete(Folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Trace(ex.Message); }
    }
}
