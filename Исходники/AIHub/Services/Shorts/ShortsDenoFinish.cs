using System.Globalization;
using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.Shorts;

internal static class ShortsDenoFinish
{
    // H3 accepts a completed take up to 1/24 s short. RTX requires the exact frame count.
    // Hold only the last frame of an accepted 24 fps film, including pre-fix checkpoints.
    internal static (string Filter, bool HoldLastFrame) PrepareInput(JsonElement video, string crop, int expectedFrames)
    {
        if (!video.TryGetProperty("nb_frames", out var count) || count.ValueKind != JsonValueKind.String ||
            !int.TryParse(count.GetString(), NumberStyles.None, CultureInfo.InvariantCulture, out var frames) || frames <= 0)
            throw new InvalidDataException("Shorts.InvalidResult");
        if (frames >= expectedFrames) return (crop, false);
        if (expectedFrames - frames != 1)
            throw new InvalidDataException("Shorts.IncompleteVideo");
        if (!video.TryGetProperty("avg_frame_rate", out var rate) || rate.ValueKind != JsonValueKind.String ||
            rate.GetString() != $"{ShortsJob.Fps}/1")
            throw new InvalidDataException("Shorts.InvalidResult");
        return (crop + ",tpad=stop_mode=clone:stop=1", true);
    }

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
