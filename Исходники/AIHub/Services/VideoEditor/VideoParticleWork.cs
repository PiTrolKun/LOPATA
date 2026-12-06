using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.VideoEditor;

public sealed record VideoParticleDraft(string Prompt, double AtSeconds = 0, bool AlignPeak = false)
{
    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(Prompt) || Prompt.Length > 2000 || !double.IsFinite(AtSeconds) || AtSeconds < 0)
            throw new InvalidDataException("VideoEditor.ParticleSettingsInvalid");
    }
}

public sealed record VideoParticleRecipe(string[] Parts, string Color, double Speed, double Duration)
{
    internal void Validate()
    {
        if (Parts is not { Length: >= 1 and <= 3 } || Parts.Distinct().Count() != Parts.Length
            || Parts.Any(part => part is not ("sparks" or "smoke" or "flash"))
            || Color is not { Length: 7 } || Color[0] != '#' || Color.Skip(1).Any(value => !char.IsAsciiHexDigit(value))
            || !double.IsFinite(Speed) || Speed is < .25 or > 3
            || !double.IsFinite(Duration) || Duration is < .3 or > 8)
            throw new InvalidDataException("VideoEditor.ParticleSettingsInvalid");
    }
}

public sealed record VideoParticleAsset(VideoParticleRecipe Recipe, double PeakSeconds);
public sealed record VideoParticleRequest(VideoParticleDraft? Draft, string TrackName, string? ReplaceClip = null, VideoParticleRecipe? Recipe = null);

internal static class VideoParticleWork
{
    private static readonly JsonSerializerOptions ModelJson = new(JsonSerializerDefaults.Web);
    private static readonly object Schema = new
    {
        type = "json_schema",
        json_schema = new
        {
            name = "particle_recipe", strict = true, schema = new
            {
                type = "object",
                properties = new
                {
                    parts = new { type = "array", minItems = 1, maxItems = 3, items = new { @enum = new[] { "sparks", "smoke", "flash" } } },
                    color = new { type = "string", pattern = "^#[0-9a-fA-F]{6}$" },
                    speed = new { type = "number", minimum = .25, maximum = 3 },
                    duration = new { type = "number", minimum = .3, maximum = 8 }
                },
                required = new[] { "parts", "color", "speed", "duration" }, additionalProperties = false
            }
        }
    };

    internal static async Task ApplyAsync(VideoProject project, VideoParticleRequest request, string work,
        Action<string, double> progress, CancellationToken token)
    {
        const string invalid = "VideoEditor.ParticleSettingsInvalid";
        var replace = project.Tracks.Where(track => track.Kind == "video" && !track.Locked)
            .SelectMany(track => track.Clips).FirstOrDefault(clip => clip.Id == request.ReplaceClip);
        var oldAsset = replace?.AssetId is { } assetId ? project.Asset(assetId) : null;
        if (request.ReplaceClip is not null && oldAsset?.Particle is null)
            throw new InvalidDataException("VideoEditor.SelectParticle");
        if (replace is null && (request.Draft is null || request.Recipe is not null || project.Tracks.Count >= 256)
            || replace is not null && (request.Recipe is null || request.Draft is not null))
            throw new InvalidDataException(invalid);
        request.Draft?.Validate();
        request.Recipe?.Validate();
        if (request.Draft is { } position && position.AtSeconds > project.Duration)
            throw new InvalidDataException("VideoEditor.ParticlePositionInvalid");

        var runtime = await VideoParticleComponents.VerifyAsync(token);
        var started = Stopwatch.StartNew();
        VideoParticleRecipe recipe;
        OutputModelUse[] models;
        if (request.Recipe is { } edited)
        {
            recipe = edited;
            models = [.. oldAsset!.Models];
        }
        else
        {
            progress("VideoEditor.ParticlePlanning", 0);
            (recipe, models) = await PlanAsync(request.Draft!.Prompt, token);
        }

        var size = Math.Min(1, 960d / Math.Max(project.Width, project.Height));
        var width = Math.Max(16, 2 * (int)Math.Round(project.Width * size / 2));
        var height = Math.Max(16, 2 * (int)Math.Round(project.Height * size / 2));
        var frameCount = (int)Math.Round(recipe.Duration * VideoParticleRenderer.Fps);
        var temp = Path.Combine(work, "particles-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var master = temp + ".mov";
        try
        {
            progress("VideoEditor.ParticleRendering", 0);
            var peak = await VideoParticleRenderer.RunAsync(runtime, temp, recipe, width, height, frameCount,
                value => progress("VideoEditor.ParticleRendering", value * .9), token);
            var facts = new OutputProvenance { Scenario = "video-editor/effekseer", CreatedUtc = project.CreatedUtc,
                ModelHistory = "recorded", Models = models, GenerationSeconds = started.Elapsed.TotalSeconds };
            progress("VideoEditor.ParticleEncoding", .9);
            var asset = await VideoAlphaOverlay.EncodeAsync(project, temp, master, VideoParticleRenderer.Fps, facts, token);
            asset.Name = request.TrackName + " · Effekseer.mov";
            asset.Particle = new(recipe, peak);

            if (replace is not null)
            {
                var previousEnd = replace.SourceIn + replace.Duration * replace.Speed;
                var trimFromEnd = Math.Max(0, oldAsset!.Duration - previousEnd);
                var minimum = Math.Min(asset.Duration, 1 / project.Fps);
                replace.SourceIn = Math.Min(replace.SourceIn, asset.Duration - minimum);
                replace.Duration = Math.Max(minimum, asset.Duration - replace.SourceIn - trimFromEnd) / replace.Speed;
                replace.AssetId = asset.Id;
            }
            else
            {
                var draft = request.Draft!;
                VideoOverlays.Insert(project, asset, request.TrackName, Math.Max(0, draft.AtSeconds - (draft.AlignPeak ? peak : 0)));
                if (project.ParticleDraft == draft) project.ParticleDraft = null;
            }
            if (replace is not null) project.Assets.Add(asset);
            OwnedProcessRegistry.Log("particles_material_ready", "VideoEditor",
                detail: $"effekseer={VideoParticleComponents.Revision};frames={frameCount};peak={VideoExport.N(peak)};elapsedMs={started.ElapsedMilliseconds}");
        }
        finally
        {
            foreach (var frame in Directory.EnumerateFiles(temp, "frame-*.png", SearchOption.TopDirectoryOnly))
                File.Delete(frame);
            Directory.Delete(temp);
        }
    }

    private static async Task<(VideoParticleRecipe Recipe, OutputModelUse[] Models)> PlanAsync(string prompt, CancellationToken token)
    {
        var storage = new StorageSettingsStore().LoadOrCreate();
        var model = (await VideoConceptModels.DiscoverAsync(storage, token)).First(c => c.Id == "core").Model;
        if (model is null) throw new InvalidOperationException("VideoEditor.ParticleModelMissing");
        var assistant = new VideoConceptAssistant(new UserContextService(new UserProfileStore(), new IpLocationService()), adaptiveContext: true);
        const string system = """
            Select parts for a transparent Effekseer overlay. Use only these parts: sparks (flying glowing particles),
            smoke (rising soft cloud), flash (short light burst). Combine parts when asked. Give a #RRGGBB color,
            playback speed from 0.25 to 3 (normal is 1), and duration in seconds from 0.3 to 8. Default to 2 seconds.
            Output only the exact JSON recipe. Never include code, paths, or explanatory text.
            """;
        try
        {
            var response = await assistant.GenerateStructuredAsync(new("core", model.Path, EngineSetSelection.ActiveId),
                system, prompt, Schema, 512, token);
            var recipe = JsonSerializer.Deserialize<VideoParticleRecipe>(response.Text, ModelJson) ?? throw new JsonException();
            recipe.Validate();
            return (recipe, [response.Model with { Role = "Effekseer recipe" }]);
        }
        catch (JsonException error) { throw new InvalidDataException("VideoEditor.ParticleSettingsInvalid", error); }
        finally { await assistant.RetireAsync(); }
    }
}
