using System.Text.Json;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.Shorts;

internal enum ShortsStage { Prepare, Generate, Upscale, Save }

internal sealed record ShortsProgress(ShortsStage Stage = ShortsStage.Prepare, string Detail = "Shorts.Preparing",
    int Fragment = 0, int Total = 0, int Step = 0, int Steps = 0, bool EstimatedTotal = false)
{
    private int PassOffset { get; init; }

    internal ShortsProgress Update(string message, int songSteps = 0, bool singleShot = false)
    {
        if (message == "Shorts.Preparing") return new();
        if (message is "Shorts.ScriptPlanning" or "Shorts.ScriptRetry" or "Shorts.TranslatingDirections" or "DenoQuality.Preparing" or "DenoQuality.GpuProbeRetry"
            || message.StartsWith("Kandinsky · ", StringComparison.Ordinal))
            return new(ShortsStage.Prepare, message);
        if (message.StartsWith("DenoQuality.", StringComparison.Ordinal) &&
            (message.EndsWith("Skipped", StringComparison.Ordinal) || message.EndsWith("Active", StringComparison.Ordinal)
                || message is "DenoQuality.MotionKept" or "DenoQuality.MotionAccepted")) return this with { Detail = message };
        if (message.StartsWith("DenoQuality.", StringComparison.Ordinal)) return new(ShortsStage.Upscale, message);
        if (KandinskyFrameProgress.TryRead(message, out var frames))
            return new(ShortsStage.Upscale, "DenoQuality.Frames", Step: frames.Processed, Steps: frames.Total);
        if (message is "Shorts.Upscaling" or "Shorts.Dlss" or "Shorts.SoftwareScale")
            return new(ShortsStage.Upscale, message);
        if (message == "Shorts.Exporting") return new(ShortsStage.Save, message);
        if (message is "VideoPrep.H3DenoTurboActive" or "SongClip.DenoTurboActive"
            or "VideoPrep.H3DenoTurboLegacyActive" or "SongClip.DenoTurboLegacyActive") return this with { Detail = message };
        if (message == "SongClip.DenoFinishing") return new(ShortsStage.Upscale, message);
        if (message == "SongClip.PlanReady") return new(ShortsStage.Prepare, message);
        if (message == "SongClip.Finalizing") return new(ShortsStage.Generate, "SongClip.MotionVerify");
        const string h3Prefix = "[H3 event] ";
        var h3 = message.StartsWith(h3Prefix, StringComparison.Ordinal);
        if (!h3 && !message.StartsWith('{')) return this;
        try
        {
            using var json = JsonDocument.Parse(h3 ? message[h3Prefix.Length..] : message);
            var value = json.RootElement;
            if (value.ValueKind != JsonValueKind.Object) return this;
            string? String(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.String ? item.GetString() : null;
            int Number(string key) => value.TryGetProperty(key, out var item) && item.ValueKind == JsonValueKind.Number
                && item.TryGetInt32(out var number) ? Math.Max(0, number) : 0;
            var index = Number("index");
            var total = Number("total");
            return String("kind") switch
            {
                "deno-quality" when String("key") is { } key && key.StartsWith("DenoQuality.", StringComparison.Ordinal) =>
                    this with { Detail = key },
                "deno-finish-progress" when total > 0 =>
                    new(ShortsStage.Upscale, "Shorts.FinishingFrames", Step: Math.Min(index, total), Steps: total),
                // The song worker numbers each pass from one. The description worker reports cumulative steps.
                "deno-pass" when !h3 && songSteps > 0 && index == Fragment && Number("offset") < songSteps =>
                    this with { PassOffset = Number("offset"), Step = Number("offset"), Steps = songSteps },
                "progress" when !h3 && songSteps > 0 && index == Fragment && index > 0 && Number("steps") > 0 =>
                    this with { Step = Math.Clamp(PassOffset + Number("step"), 0, songSteps), Steps = songSteps },
                // The worker estimate subtracts overlap even when there is no preceding fragment.
                "pass" when h3 && index == 1 && singleShot =>
                    new(ShortsStage.Generate, "Shorts.Generating", 1, 1),
                "pass" or "chunk-start" when index > 0 =>
                    new(ShortsStage.Generate, "Shorts.Generating", index, total, EstimatedTotal: h3),
                "progress" when h3 && Detail == "Shorts.Generating" && Fragment > 0 && Number("total") > 0 =>
                    this with { Step = Math.Min(Number("value"), Number("total")), Steps = Number("total") },
                "progress" when !h3 && index > 0 && Number("steps") > 0 =>
                    new(ShortsStage.Generate, "Shorts.Generating", index, total,
                        Math.Min(Number("step"), Number("steps")), Number("steps")),
                "chunk" or "cached" when !h3 && index > 0 =>
                    new(ShortsStage.Generate, "Shorts.FragmentReady", index, total, 1, 1),
                "analysis" or "planner" when !h3 => new(ShortsStage.Prepare, "Shorts.Planning"),
                "stage" => UpdateEngineStage(h3, String("stage") ?? String("text")),
                _ => this
            };
        }
        catch (JsonException) { return this; }
    }

    private ShortsProgress UpdateEngineStage(bool h3, string? stage) => stage switch
    {
        "montage-analysis" => new(ShortsStage.Prepare, "SongClip.MontageAnalysis"),
        "montage-assembly" or "assembling" => new(ShortsStage.Generate, "Shorts.Assembling"),
        "deno-finish" => new(ShortsStage.Upscale, "SongClip.DenoFinishing"),
        "decoding" when h3 => this with { Detail = "VideoPrep.H3Stage.decoding", Step = 0, Steps = 0 },
        "sampling" or "render" => this with { Stage = ShortsStage.Generate, Detail = "Shorts.Generating" },
        "conditioning" or "loading-text-encoder" or "loading-vae" or "loading-diffusion" or "connecting-plans" when h3 =>
            this with { Detail = "VideoPrep.H3Stage." + stage },
        _ => this
    };
}
