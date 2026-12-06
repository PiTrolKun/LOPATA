using System.IO;

namespace AIHub.Services.VideoEditor;

internal static class VideoParticleRenderer
{
    internal const int Fps = 30;

    internal static async Task<double> RunAsync(string runtime, string output, VideoParticleRecipe recipe, int width, int height,
        int frames, Action<double> progress, CancellationToken token)
    {
        var files = VideoParticleComponents.RuntimeFiles.ToDictionary(path => "/runtime/" + path,
            path => RuntimeFileAudit.Contained(runtime, path), StringComparer.Ordinal);
        const string prefix = "AIHub.VideoParticle.";
        var resources = typeof(VideoParticleRenderer).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).ToDictionary(name =>
                "/presets/" + (name.EndsWith(".png", StringComparison.Ordinal) ? "Texture/" : "") + name[prefix.Length..],
                StringComparer.Ordinal);
        var result = await VideoWebGlRenderer.RunAsync(new("AIHub.VideoParticleRendererScript", files, resources, "/runtime/effekseer.js"),
            output, new { width, height, fps = Fps, frames, parts = recipe.Parts, color = recipe.Color, speed = recipe.Speed },
            width, height, frames, TimeSpan.FromMinutes(3), "VideoEditor.RuntimeParticleFailed", progress, token);
        var peak = result.GetProperty("peak").GetInt32();
        if (peak < 0 || peak >= frames) throw new IOException("VideoEditor.RuntimeParticleFailed");
        OwnedProcessRegistry.Log("particles_rendered", "VideoEditor",
            detail: $"frames={frames};size={width}x{height};renderer={result.GetProperty("renderer").GetString()}");
        return peak / (double)Fps;
    }
}
