using System.IO;
using System.Text.Json;

namespace AIHub.Services.Character3D;

internal sealed record ScenePoseJob(ScenePoseFacts Facts, bool Male, ScenePoseAdvice? Reuse)
{
    internal static void Stage(string folder, CharacterProject project, JsonElement message)
    {
        if (!File.Exists(Path.Combine(folder, "contour.png"))) return;
        var actors = project.Tip.Scene.GetProperty("objects").EnumerateArray().Where(o =>
            (!o.TryGetProperty("visible", out var visible) || visible.ValueKind != JsonValueKind.False) &&
            o.GetProperty("kind").GetString() is "female" or "male").Take(2).ToArray();
        if (actors.Length != 1) return;
        var facts = message.TryGetProperty("poseFacts", out var data) && data.ValueKind == JsonValueKind.Object
            ? data.Deserialize<ScenePoseFacts>(SceneArchive.Json) : null;
        ScenePoseAdvice? reuse = null;
        if (message.TryGetProperty("retry", out var retry))
        {
            // SceneRetry.CopyInputs already verified and copied this exact variant's immutable guides.
            var result = project.Results.FirstOrDefault(r => r.Asset == retry.GetString() && r.Role == "stylized"
                && r.Revision == project.Tip.Id && r.Branch == project.Branch);
            if (result?.PoseAdvice is { Status: "gemma", Valid: true } previous) reuse = previous;
        }
        var plan = new ScenePoseJob(facts ?? ScenePoseFacts.Unknown, actors[0].GetProperty("kind").GetString() == "male", reuse);
        Save(folder, "pose-plan.json", plan);
    }

    internal static T? Load<T>(string folder, string name) where T : class
    {
        var path = Path.Combine(folder, name);
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, SceneArchive.Json) ?? throw new InvalidDataException("pose");
    }

    internal static void Save<T>(string folder, string name, T value) =>
        SceneArchive.Atomic(Path.Combine(folder, name), stream => JsonSerializer.Serialize(stream, value, SceneArchive.Json));

    internal static ScenePoseDraw? Completed(string folder) => Load<ScenePoseDraw>(folder, "pose-draw.json");

    internal ScenePoseDraw Finish(string folder, ScenePoseAdvice advice, string original)
    {
        if (!advice.Valid) throw new InvalidDataException("pose");
        var draw = new ScenePoseDraw(ScenePose.Compose(original, advice), advice);
        Save(folder, "pose-draw.json", draw);
        return draw;
    }
}

internal sealed record ScenePoseDraw(string Prompt, ScenePoseAdvice Advice);
