using System.IO;

namespace AIHub.Services.Character3D;

internal static class SceneRetry
{
    internal static int NewSeed(IEnumerable<SceneResult> results, string revision)
    {
        var used = results.Where(r => r.Revision == revision && r.Seed.HasValue).Select(r => r.Seed!.Value).ToHashSet();
        int seed;
        do seed = Random.Shared.Next(1, int.MaxValue); while (used.Contains(seed));
        return seed;
    }

    // Only staged inputs of an existing result may be reused. No paths or filenames come from the web view.
    internal static void CopyInputs(SceneArchive store, IEnumerable<SceneResult> results, string branch, string revision,
        string role, string? key, string folder)
    {
        var result = results.FirstOrDefault(r => r.Asset == key && r.Branch == branch && r.Role == role && r.Revision == revision)
            ?? throw new InvalidDataException("result");
        var inputs = result.Inputs;
        var valid = role switch
        {
            "drawing" => inputs.Count == 2 && inputs.ContainsKey("portrait") && inputs.ContainsKey("contour"),
            "hybrid" => inputs.Count == 2 && inputs.ContainsKey("source") && inputs.ContainsKey("mask"),
            "stylized" => inputs.ContainsKey("source") && !inputs.ContainsKey("mask") &&
                (inputs.Count == 1 || inputs.ContainsKey("contour")) &&
                (!inputs.ContainsKey("portrait") || inputs.Count == 3),
            _ => false
        };
        if (!valid) throw new InvalidDataException("inputs");
        foreach (var (name,asset) in inputs)
        {
            var ext = Path.GetExtension(asset);
            if (name is not ("source" or "contour" or "angles" or "appearance" or "mask" or "portrait")
                || ext != ".png" && !(name == "appearance" && ext is ".jpg" or ".webp"))
                throw new InvalidDataException("asset");
            File.Copy(store.PathFor(asset), Path.Combine(folder, name + ext));
        }
    }
}
