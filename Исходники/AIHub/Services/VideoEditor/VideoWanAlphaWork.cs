using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.VideoEditor;

public sealed record VideoWanAlphaDraft(string Prompt, double AtSeconds = 0, double Duration = 2,
    int Width = 832, int Height = 480, long Seed = 558449140107503)
{
    internal const int Fps = 16;
    internal int Frames => (int)Math.Round((Duration * Fps - 1) / 4) * 4 + 1;
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Prompt) || Prompt.Length > 2000 || !double.IsFinite(AtSeconds) || AtSeconds < 0 ||
            !double.IsFinite(Duration) || Duration is < .5 or > 4 || Width is < 256 or > 1024 || Height is < 256 or > 1024 ||
            Width % 16 != 0 || Height % 16 != 0 || Seed < 0)
            throw new InvalidDataException("VideoEditor.WanSettingsInvalid");
    }
}

public sealed record VideoWanAlphaRequest(VideoWanAlphaDraft Draft, string TrackName);

internal static class VideoWanAlphaWork
{
    internal static async Task ApplyAsync(VideoProject project, VideoWanAlphaRequest request, string work,
        Action<string, double> progress, CancellationToken token)
    {
        var draft = request.Draft;
        draft.Validate();
        if (draft.AtSeconds > project.Duration || project.Tracks.Count >= 256)
            throw new InvalidDataException("VideoEditor.WanSettingsInvalid");
        var storage = new StorageSettingsStore().LoadOrCreate();
        var root = storage.Models.Locations.FirstOrDefault(location => Path.IsPathFullyQualified(location.Path))?.Path
            ?? throw new InvalidOperationException("VideoEditor.StorageRequired");
        var cards = VideoWanAlphaCatalog.Cards(root);
        const string scriptName = "wan_alpha_worker.py";
        var tools = Path.Combine(AppContext.BaseDirectory, "Tools");
        using (var source = typeof(VideoWanAlphaWork).Assembly.GetManifestResourceStream("AIHub.WanAlphaWorker")!)
            await RuntimeFileAudit.VerifyAsync("Video.WanAlpha.Adapter", tools, ApplicationBuildVersion.Value,
                [new(scriptName, source.Length, Convert.ToHexString(SHA256.HashData(source)))], token);
        progress("VideoEditor.WanPreparing", 0);
        void Log(string message) => OwnedProcessRegistry.Log("wan_alpha_runtime", "VideoEditor", detail: message);
        var downloaded = new WanProgress(value => progress("VideoEditor.WanPreparing", value.TotalBytes > 0
            ? Math.Clamp(value.DownloadedBytes / (double)value.TotalBytes, 0, 1) * .1 : 0));
        var environment = await VideoVaceRuntime.PrepareComfyAsync(cards, VideoWanAlphaCatalog.Id, "Video.WanAlpha.Launch.",
            "VideoEditor.WanPreparingFailed", 8, token, Log, download: downloaded);
        var weights = cards.Single(card => card.ModelArtifactId == VideoWanAlphaCatalog.Id);
        var modelRoot = Path.Combine(weights.InstallDirectory, "split_files");
        var output = Path.Combine(work, "wan-alpha-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var requestPath = Path.Combine(work, "wan-alpha-request.json");
        await File.WriteAllTextAsync(requestPath, JsonSerializer.Serialize(new
        {
            Draft = new { draft.Prompt, draft.Width, draft.Height, draft.Frames, draft.Seed },
            Environment = new { environment.Libraries, environment.Comfy, environment.Python.Device, environment.Python.FreeBytes },
            Output = output,
            Folders = new[] { "diffusion_models", "text_encoders", "vae", "loras" }.ToDictionary(category => category,
                category => Path.Combine(modelRoot, category), StringComparer.Ordinal),
            Models = new { VideoWanAlphaCatalog.Diffusion, VideoWanAlphaCatalog.Encoder, VideoWanAlphaCatalog.RgbVae,
                VideoWanAlphaCatalog.AlphaVae, VideoWanAlphaCatalog.Lora }
        }), token);
        var started = Stopwatch.StartNew();
        try
        {
            await RenderAsync(environment, Path.Combine(tools, scriptName), requestPath, draft.Frames, progress, token);
            var facts = new OutputProvenance { Scenario = "video-editor/wan-alpha", CreatedUtc = project.CreatedUtc,
                ModelHistory = "recorded-inference", GenerationSeconds = started.Elapsed.TotalSeconds,
                Models = [new(VideoWanAlphaCatalog.Repository, "Wan2.1 14B FP8 and Wan-Alpha 2.1", VideoWanAlphaCatalog.Revision,
                    "RGBA video generation with UMT5, RGBA LoRA and two VAEs")] };
            progress("VideoEditor.ParticleEncoding", .95);
            var asset = await VideoAlphaOverlay.EncodeAsync(project, output, output + ".mov", VideoWanAlphaDraft.Fps, facts, token);
            asset.Name = "Wan-Alpha · " + request.TrackName + ".mov";
            asset.WanAlpha = draft;
            VideoOverlays.Insert(project, asset, request.TrackName, draft.AtSeconds);
            if (project.WanAlphaDraft == draft) project.WanAlphaDraft = null;
        }
        finally
        {
            foreach (var frame in Directory.EnumerateFiles(output, "frame-*.png", SearchOption.TopDirectoryOnly)) File.Delete(frame);
            Directory.Delete(output);
        }
    }

    private static async Task RenderAsync(VideoVaceEnvironment environment, string script, string request, int frames,
        Action<string, double> progress, CancellationToken token)
    {
        var start = new ProcessStartInfo(environment.Python.Python) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8 };
        ManagedPythonLaunch.ScriptArguments(start, [script, request], extendedImportRoot: VideoH3Runtime.RuntimeRoot);
        using var process = await ApplicationInspector.StartWorkerAsync(start, "Video.WanAlpha.Generate", token,
            environment.Python.Entry.Id, environment.Python.Device, VideoWanAlphaCatalog.Id);
        using var stop = token.Register(() => { try { if (!process.HasExited) process.Kill(true); } catch (InvalidOperationException) { } });
        var errors = process.StandardError.ReadToEndAsync();
        var result = false;
        while (await process.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.Length < 2 || line[0] != '{') continue;
            using var json = JsonDocument.Parse(line);
            var data = json.RootElement;
            switch (data.GetProperty("event").GetString())
            {
                case "stage":
                    progress(data.GetProperty("name").GetString() == "decoding" ? "VideoEditor.WanDecoding" : "VideoEditor.WanSampling", .12);
                    break;
                case "progress":
                    progress("VideoEditor.WanSampling", .12 + .73 * Math.Clamp(data.GetProperty("step").GetInt32()
                        / Math.Max(1d, data.GetProperty("total").GetInt32()), 0, 1));
                    break;
                case "hardware":
                    OwnedProcessRegistry.Log("wan_alpha_device", "VideoEditor", process.Id, line);
                    break;
                case "result":
                    result = data.GetProperty("frames").GetInt32() == frames && data.GetProperty("alpha_min").GetInt32() <= 32
                        && data.GetProperty("alpha_max").GetInt32() >= 96 && data.GetProperty("soft_pixels").GetInt32() > 0;
                    OwnedProcessRegistry.Log("wan_alpha_alpha", "VideoEditor", process.Id, line);
                    break;
            }
        }
        await process.WaitForExitAsync(CancellationToken.None);
        var stderr = await errors;
        token.ThrowIfCancellationRequested();
        if (process.ExitCode != 0 || !result)
            throw VideoGenerationWorkerCrashException.FromExit(process.ExitCode,
                "VideoEditor.RuntimeWanFailed: " + stderr[^Math.Min(stderr.Length, 8000)..]);
    }

    private sealed class WanProgress(Action<ManagedModelDownloadProgress> report) : IProgress<ManagedModelDownloadProgress>
    {
        public void Report(ManagedModelDownloadProgress value) => report(value);
    }
}
