using System.IO;
using AIHub.Models;

namespace AIHub.Services.VideoRepair;

internal sealed partial class VideoRepairSession
{
    internal sealed record Reservation(string File, string JobId);

    internal VrpJob NewJob(VrpLayer layer)
    {
        var edit = layer.Edit.Clone();
        var times = Project.Times;
        var duration = times[edit.EndFrame]-times[edit.StartFrame];
        if (duration > 10.001) throw new InvalidDataException("VideoRepair.Length");
        if (edit.Method != "surface" && string.IsNullOrWhiteSpace(edit.Prompt))
            throw new InvalidDataException("VideoRepair.NeedPrompt");
        if (edit.Method != "model" && !edit.Anchors.Any(a => !a.Invisible && a.Frame >= edit.StartFrame && a.Frame < edit.EndFrame
                && a.Strokes.Any(s => !s.Protect && !s.Subtract)))
            throw new InvalidDataException("VideoRepair.NeedMask");
        // Use the available neighbouring frames for short model windows, including near the end.
        var start = edit.StartFrame;
        var end = edit.EndFrame;
        const double window = 124.0/24;
        while (edit.Method != "surface" && times[end]-times[start] < window - .0001 && (start > 0 || end < Project.FrameCount))
        {
            if (start > 0 && (end == Project.FrameCount || times[edit.StartFrame]-times[start] <= times[end]-times[edit.EndFrame])) start--;
            else end++;
        }
        return new VrpJob { LayerId = layer.Id, Edit = edit, Stage = "Preparing", IncludedIds = Included(Project),
            ContextStart = start, ContextEnd = end };
    }

    internal async Task RunAsync(VrpJob job, string title, CancellationToken token, BackgroundOperationState? restored = null)
    {
        var p = Project;
        var controller = ApplicationBackgroundOperations.Current;
        if (restored == null && controller?.BlocksNewWork == true)
            throw new InvalidOperationException(BackgroundWorkNotice.Key);
        using var audit = ComponentAudit.CaptureOperation();
        using var capture = ComponentAudit.CaptureLog(Trace);
        p.Job = job;
        var keep = false;
        try
        {
            await Store.SaveAsync();
            var reservation = new Reservation(Store.FilePath,job.Id);
            await ApplicationBackgroundOperations.RunAsync(Kind,title,Store.FilePath,reservation, async ct =>
            {
                job.Paused = false;
                try
                {
                    if (p.Layers.Any(l => l.Variants.Any(v => v.Id == job.Id))) return Store.FilePath;
                    await ProcessAsync(job,ct);
                    ct.ThrowIfCancellationRequested();
                    var layer = p.Layers.Single(l => l.Id == job.LayerId);
                    var result = new VrpVariant { Id = job.Id, Edit = job.Edit.Clone(), VideoId = job.ResultId,
                        MaskId = job.MaskId, Model = job.Edit.Method == "surface" ? "Surface" : job.Edit.Lite ? "H3 Lite" : "H3",
                        Revision = job.ModelRevisions.FirstOrDefault() ?? "", ModelIds = job.ModelIds,
                        ModelRevisions = job.ModelRevisions, ModelRoles = job.ModelRoles };
                    layer.Variants.Add(result);
                    p.Job = null;
                    try { await Store.SaveAsync(); }
                    catch { layer.Variants.Remove(result); p.Job = job; throw; }
                    return Store.FilePath;
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    job.Paused = true;
                    await Store.SaveAsync();
                    throw new OperationCanceledException(ct);
                }
            },token,restored,historyProjectName:p.Title,plannedMediaOutput:Store.FilePath);
        }
        catch (OperationCanceledException) when (ApplicationBackgroundOperations.ExitToken.IsCancellationRequested)
        {
            keep = true;
            throw;
        }
        finally
        {
            if (!keep && p.Job == job)
            {
                p.Job = null;
                await Store.SaveAsync();
            }
            if (!keep) await Task.Run(Store.CollectUnused);
        }
    }

    private async Task ProcessAsync(VrpJob job, CancellationToken token)
    {
        var p = Project;
        var e = job.Edit;
        async Task Commit(string stage)
        {
            job.Stage = stage;
            await Store.SaveAsync();
            ApplicationBackgroundOperations.Current?.SaveCheckpoint(new { job.Id, job.Stage });
            token.ThrowIfCancellationRequested();
        }
        void Report(string key) => Progress?.Invoke(key,0,0);
        if (job.InputId.Length == 0)
        {
            Report("Preparing");
            var input = Temp(".mp4"); var track = Temp(".mkv"); var native = Temp(".mkv");
            await RunMediaAsync(new { Op = "snapshot",Source,p.Width,p.Height,p.Times,
                First = job.ContextStart, Stop = job.ContextEnd, Edit = e,
                Layers = await Patches(job.IncludedIds,token),Cache = Path.Combine(Folder,"contour"),Dest = input, Mask = track, Native = native },token,"Preparing");
            var id = await PutAsync(input,token);
            var maskId = await PutAsync(native,token);
            job.TrackId = await PutAsync(track,token);
            job.InputId = id; job.MaskId = maskId;
            await Commit("Generating");
        }
        if (job.RawId.Length == 0)
        {
            Report("Generating");
            var video = await GetAsync(job.InputId,token);
            Reports.ReportEvents.Video(job.InputId, p.Width, p.Height,
                job.ContextStart >= 0 && job.ContextEnd > job.ContextStart && job.ContextEnd < p.Times.Length
                    ? p.Times[job.ContextEnd] - p.Times[job.ContextStart] : null);
            var matte = await GetAsync(job.TrackId,token);
            var output = Temp(".mp4");
            if (e.Method == "surface")
            {
                var anchor = e.Anchors.First(a => !a.Invisible && a.Frame>=e.StartFrame && a.Frame<e.EndFrame && a.Strokes.Any(s=>!s.Protect && !s.Subtract));
                await RunMediaAsync(new { Op = "surface", Source = video, Mask = matte, Dest = output,
                    Anchor = (int)Math.Round((p.Times[anchor.Frame]-p.Times[job.ContextStart])*24) },token,"Generating");
            }
            else
            {
                var reference = e.SampleId == "" ? null : await GetAsync(e.SampleId,token);
                Reports.ReportEvents.Image(reference, e.SampleId);
                await ApplicationBackgroundOperations.RetireModelsAsync();
                var runtime = await components.RuntimeAsync(e.Lite,e.ControlNet,Trace,token,e.Method=="detail" && e.Expression);
                var request = new VideoRepairEdit(video,matte,reference,e.Prompt,e.Seed,output,e.Method=="detail",e.Method=="detail" && e.Expression);
                var dir = Temp(".job");
                Directory.CreateDirectory(dir);
                await runtime.GenerateAsync(request,dir,Trace,(i,total) => Progress?.Invoke("Generating",i,total),token);
                job.ModelIds = runtime.Models.Select(m => m.Id).ToArray();
                job.ModelRevisions = runtime.Models.Select(m => m.Revision).ToArray();
                job.ModelRoles = runtime.Models.Select(m => m.Role).ToArray();
            }
            job.RawId = await PutAsync(output,token);
            await Commit("Finishing");
        }
        if (job.ResultId.Length == 0)
        {
            Report("Finishing");
            var aligned = Temp(".mp4");
            await RunMediaAsync(new { Op = "align",Source = await GetAsync(job.RawId,token),Dest = aligned,p.Times,
                First = job.ContextStart,Stop = job.ContextEnd, Edit = e },token);
            job.ResultId = await PutAsync(aligned,token);
            await Commit("Ready");
        }
    }
}
