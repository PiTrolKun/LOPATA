using System.IO;
using AIHub.Services.Character3D;

namespace AIHub.Services.CharacterCards;

internal sealed partial class CardEngine
{
    internal static string? AppearanceFile(string folder) =>
        new[] { "appearance.png", "appearance.jpg", "appearance.webp" }
            .Select(name => Path.Combine(folder, name)).SingleOrDefault(File.Exists);

    internal static void CopyAppearance(SceneArchive store, System.Text.Json.JsonElement scene, string? asset, string folder)
    {
        if (asset == null || !SceneArchive.ValidAsset(asset) || Path.GetExtension(asset) is not (".png" or ".jpg" or ".webp")
            || !scene.TryGetProperty("refs", out var refs)
            || !refs.EnumerateArray().Any(r => r.GetProperty("asset").GetString() == asset))
            throw new InvalidDataException("appearance");
        // Preserve the actual file from this revision, including the full card and original resolution.
        File.Copy(store.PathFor(asset), Path.Combine(folder, "appearance" + Path.GetExtension(asset)));
    }

    // A masked edit and a legacy checkpoint must retain their exact original reference.
    internal static string[] FrameReferences(string folder, bool masked)
    {
        var contour = Path.Combine(folder, "contour.png");
        var portrait = Path.Combine(folder, "portrait.png");
        if (masked || !File.Exists(contour)) return [Path.Combine(folder, "source.png")];
        var angles = Path.Combine(folder, "angles.png");
        if (AppearanceFile(folder) is { } original)
            return File.Exists(angles) ? [original, contour, angles] : [original, contour];
        if (File.Exists(angles)) return [contour, angles];
        return File.Exists(portrait) ? [contour, portrait] : [contour];
    }

    internal async Task<string> DrawFrameAsync(string folder, int seed, bool masked, IProgress<int> progress,
        CancellationToken token, Action<string>? poseStage = null)
    {
        var source=Path.Combine(folder,"source.png");
        using var check=File.OpenRead(source);
        var image=System.Windows.Media.Imaging.BitmapFrame.Create(check,
            System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation, System.Windows.Media.Imaging.BitmapCacheOption.None);
        var width=image.PixelWidth;
        var height=image.PixelHeight;
        var size=IdeogramSizes.Fit(width,height,Math.Max(width,height));
        var session=Path.Combine(folder,"session");
        var prompt=await File.ReadAllTextAsync(Path.Combine(folder,"prompt.txt"),token);
        var references = FrameReferences(folder, masked);
        var pose = !masked && File.Exists(Path.Combine(folder, "contour.png"))
            ? await PreparePoseAsync(folder, prompt, poseStage, token) : null;
        if (pose != null)
        {
            prompt = pose.Prompt;
            poseStage?.Invoke(pose.Advice.Status);
        }
        token.ThrowIfCancellationRequested();
        var painting=await DrawAsync(prompt,references,size.Width,size.Height,session,seed,progress,token,
            poseReferences: references.Length == 3, poseAdvisor: pose?.Advice.Advisor);
        if(!masked)return painting;
        var result=Path.Combine(folder,"hybrid.png");
        var request=ImageGenerationSessionStore.Load(session).Turns.Single().Request;
        var facts=new OutputProvenance
        {
            Scenario="character_3d/hybrid",CreatedUtc=DateTimeOffset.UtcNow, ModelHistory="recorded",
            Models=[new(request.ModelId,request.ModelId,request.Metadata?.ArtistRevision ?? "unknown","artist")]
        };
        await Task.Run(()=>FrameRetouch.Composite(source,painting,Path.Combine(folder,"mask.png"),result,facts,token),token);
        return result;
    }
}
