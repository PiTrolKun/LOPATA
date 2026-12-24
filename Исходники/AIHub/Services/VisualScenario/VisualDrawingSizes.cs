using AIHub.Models;

namespace AIHub.Services.VisualScenario;

internal static class VisualDrawingSizes
{
    internal sealed record Preset(string Aspect, int Width, int Height)
    {
        internal int Side => Math.Max(Width, Height);
        internal string Id => $"{Width}x{Height}";
    }

    private static readonly int[] Standard = [512, 768, 1024, 1536, 2048];

    // Keep the original aspect even when a short side is rounded to a multiple of 16.
    internal static readonly Preset[] Realism = IdeogramSizes.Ratios
        .SelectMany(r => IdeogramSizes.Options(r.Width, r.Height)
            .Select(s => new Preset($"{r.Width}:{r.Height}", s.Width, s.Height))).ToArray();

    internal static (int Width, int Height)[] Ratios(string artist) =>
        artist == VisualComponents.Realism ? IdeogramSizes.Ratios : ImageGenerationDimensions.Ratios;

    internal static IEnumerable<(int Side, string Label)> Options(VisualProject project) =>
        project.Artist == VisualComponents.Realism
            ? Realism.Where(p => p.Aspect == project.Aspect).Select(p => (p.Side, $"{p.Width}×{p.Height}"))
            : Standard.Select(side => (side, side.ToString()));

    internal static void Normalize(VisualProject project)
    {
        if (!Ratios(project.Artist).Any(r => $"{r.Width}:{r.Height}" == project.Aspect))
            project.Aspect = "1:1";
        project.Size = Options(project).MinBy(item => Math.Abs((long)item.Side - project.Size)).Side;
    }

    internal static (int Width, int Height) Resolve(VisualProject project, ImageGenerationModel model)
    {
        var ratio = Ratios(project.Artist).First(r => $"{r.Width}:{r.Height}" == project.Aspect);
        return VisualComponents.ArtistSize(model, ratio.Width, ratio.Height, project.Size);
    }
}
