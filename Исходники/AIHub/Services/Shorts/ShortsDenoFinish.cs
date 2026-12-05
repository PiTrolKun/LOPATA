using System.IO;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.Shorts;

internal static class ShortsDenoFinish
{
    internal static async Task<(string File, OutputModelUse Model)> RunAsync(ShortsJob job, string source, string crop,
        Action<string> report, CancellationToken token, KandinskyVsr? kandinsky)
    {
        var profile = job.Description?.Deno ?? throw new InvalidDataException("Shorts.InvalidJob");
        var python = await ManagedPythonRuntime.ResolveAsync("cuda", token, log: report);
        var runtime = await SongClipDenoComponents.PrepareRuntimeAsync(job.ModelsRoot, job.Connections,
            python, profile.UsesAcceleration, report, token);
        var work = ShortsJob.Assets.Resolve(job.Id, "rtx");
        var result = await VideoH3DenoFinish.RunAsync(python, runtime, work, source,
            $"{crop},scale={ShortsJob.Width}:{ShortsJob.Height}:flags=lanczos,setsar=1,format=yuv420p",
            ShortsJob.Width, ShortsJob.Height, job.OutputWidth / ShortsJob.Width, job.OutputFrames, 88, true,
            report, token, kandinsky, crop, job.OutputSeconds);
        return (result, VideoH3DenoFinish.Model(runtime));
    }
}
