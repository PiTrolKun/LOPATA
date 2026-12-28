using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.SongClip;
using AIHub.Services.VideoConverter;

namespace AIHub.Services;

internal static class GenerationHistory
{
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        VideoRepair.VrpStore.Extension, ".mp4", ".m4v", ".mov", ".mkv", ".webm", ".avi", ".mp3", ".wav", ".flac", ".opus", ".ogg", ".m4a", ".aac", ".svg"
    };

    internal static bool Includes(BackgroundOperationState state) => !state.Private && (state.Kind is
        VideoRepair.VideoRepairSession.Kind or "music.generate" or "music.cover" or "music.video" or
        "image_generation.simple" or "image_generation.professional" or
        "image_generation.professional.text" or "image-utility" or "image-shell" or
        "vector-graphics.generate" or "vector-editor.generate" or "animated-assets.model" or
        "video.h3.generate" or "video.vace13.generate" or "video.shorts" or "video.editor" or
        "video.preparation.export" or "video.preparation.reference_images" or "video-converter" or
        "video-upscale" or "video-upscale-partial" or "throwing_games.round_target_image" or "throwing_games.part_texture"
        || state.Kind.StartsWith("song.clip", StringComparison.Ordinal)
        || state.Kind == "visual_scenario.drawing")
        && (state.Kind != "video.editor" || Value(state.Input, "Action") is "export" or "music");

    internal static MediaGenerationHistory Begin(BackgroundOperationState state)
    {
        var project = Value(state.Input, "ProjectName");
        if (string.IsNullOrWhiteSpace(project) && state.Project is { } path && Path.IsPathFullyQualified(path) &&
            Path.GetExtension(path).StartsWith(".lopata", StringComparison.OrdinalIgnoreCase))
            project = Path.GetFileNameWithoutExtension(path);
        string? planned = Value(state.Input, "OutputPath") ?? Value(state.Input, "Destination") ?? Value(state.Input, "Output");
        return new(state.ElapsedSeconds == 0 ? DateTimeOffset.UtcNow : null, project, MediaPaths([planned]));
    }

    internal static string Scenario(BackgroundOperationState state, Func<string, string> localize) => state.Kind switch
    {
        "music.generate" => localize("Music.Title"),
        "image_generation.simple" => localize("Generation.Title"),
        "image_generation.professional" or "image_generation.professional.text" => localize("ProfessionalImage.Title"),
        "video.h3.generate" or "video.vace13.generate" or "video.preparation.export" or "video.preparation.reference_images" => localize("VideoGeneration.Title"),
        VideoRepair.VideoRepairSession.Kind => localize("VideoRepair.Title"),
        _ when state.Kind.StartsWith("song.clip", StringComparison.Ordinal) => SongLabel(state.Input, localize),
        _ => state.Title
    };

    private static string SongLabel(JsonElement input, Func<string, string> localize)
    {
        var title = localize("SongClip.Title");
        if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("Settings", out var settings)
            && settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("Deno", out var deno)
            && Value(deno, "UltraProfile") is { } profile && SongClipUltra.IsValid(profile)
            && deno.TryGetProperty("Width", out var w) && w.ValueKind == JsonValueKind.Number && w.TryGetInt32(out var width)
            && deno.TryGetProperty("Height", out var h) && h.ValueKind == JsonValueKind.Number && h.TryGetInt32(out var height))
            return title + " · " + SongClipUltra.Label(profile, Math.Min(width, height), localize);
        return title;
    }

    internal static string[] ResultPaths<T>(T result) => result switch
    {
        string path => MediaPaths([path]),
        SongClipResult clip => MediaPaths([clip.File]),
        ProfessionalImageRun image => MediaPaths([image.Path]),
        ImageGenerationTurn turn => MediaPaths(turn.Results.Where(image => image.ProcessingError is null)
            .Select(image => image.Exported && image.ExportPath is { } exported
                ? exported : ImageGenerationOutput.PathFor(turn.Request, image.Index))),
        ImageUtilityJob images => MediaPaths(images.Items.Select(image => image.OutputPath)),
        MusicCoverRun cover => MediaPaths(cover.Ready),
        ConversionJob conversion => MediaPaths(conversion.Items.Select(item => item.Output?.Path)),
        IEnumerable<string> paths => MediaPaths(paths),
        _ => []
    };

    internal static string[] MediaPaths(IEnumerable<string?> paths) => paths.OfType<string>()
        .Where(path => Path.IsPathFullyQualified(path) && (MediaExtensions.Contains(Path.GetExtension(path)) ||
            ImageUtilitySources.SupportedExtensions.Contains(Path.GetExtension(path))))
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private static string? Value(JsonElement input, string name)
    {
        if (input.ValueKind != JsonValueKind.Object) return null;
        foreach (var property in input.EnumerateObject())
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
                return property.Value.GetString();
        return null;
    }

    internal sealed class Measure(string kind, Func<double> elapsed)
    {
        internal string Kind { get; } = kind;
        internal Func<double> Elapsed { get; } = elapsed;
        internal double? PublishedSeconds { get; set; }
        internal bool IsSingleImageUtilityOutput { get; set; }
        internal string? ProjectName { get; set; }
        internal string[]? Outputs { get; set; }
    }

    private static readonly AsyncLocal<Measure?> Clock = new();
    internal static Measure? CurrentMeasure { get => Clock.Value; set => Clock.Value = value; }
    internal static double? ActiveSeconds => CurrentMeasure?.Elapsed();

    internal static string FormatDuration(double seconds)
    {
        var elapsed = TimeSpan.FromSeconds(seconds);
        return $"{(long)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }

    internal static double? MeasurePublication(string kind)
    {
        if (CurrentMeasure is not { } clock || clock.Kind != kind) return null;
        return clock.PublishedSeconds = clock.Elapsed();
    }
}
