using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AIHub.Services.ThrowingGames;

internal sealed record ThrowingGameEditorStep(string Name, ThrowingGamePerspective? View,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool HubUnlocked = false);

internal sealed partial class ThrowingGameProjects
{
    private string EditorStepPath(ThrowingGameProject project) => Path.Combine(
        Path.GetDirectoryName(FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id))!, "editor-step.json");

    internal ThrowingGameEditorStep? ReadEditorStep(ThrowingGameProject project)
    {
        using var input = OpenCollisionDocument(EditorStepPath(project));
        return input is { Length: > 0 and <= 512 } ? JsonSerializer.Deserialize<ThrowingGameEditorStep>(input, Json) : null;
    }

    internal void RememberEditorStep(ThrowingGameProject project, ThrowingGameEditorStep step) =>
        WriteAtomic(EditorStepPath(project), file => JsonSerializer.Serialize(file, step, Json), overwrite: true);

    internal async Task<string?> InferEditorStepAsync(ThrowingGameProject project, CancellationToken token)
    {
        var scene = project.Scene;
        if (project.WorldSettings.Perspective == ThrowingGamePerspective.Top)
        {
            if (scene[CameraKey] is not null) return "Camera";
            if (scene[StandPlacementsKey] is not null) return "IntegratedStand";
            if (scene[PartsKey] is not null) return "Parts";
            if (scene[RoundTargetKey] is not null) return "RoundTarget";
            if (scene[LauncherKey] is not null) return "Launcher";
        }
        else if (project.WorldSettings.Perspective == ThrowingGamePerspective.Side)
        {
            if (scene[SideCameraKey] is not null) return "Camera";
            if (scene[SideStandPlacementsKey] is not null) return "IntegratedStand";
            if (scene[PartsKey] is not null) return "Parts";
            if (scene[RoundTargetKey] is not null) return "RoundTarget";
            if (scene[CannonKey] is not null) return "Cannon";
        }
        if (scene[ProjectileKey] is not null) return "Projectile";
        if (scene[WorldKey]?[LayoutKey] is null) return null;

        var current = await GetCollisionSceneAsync(project, token);
        if (await LoadObjectZonesAsync(current, token) is not null) return "ObjectZones";
        if (current.Camera.View == ThrowingGamePerspective.Side && await LoadSideCollisionAsync(current, token) is not null)
            return "SideAssembly";
        if (await LoadCalibrationAsync(current, token) is not null)
            return current.Camera.View == ThrowingGamePerspective.Top ? "Calibration" : "Stand";
        return "Layout";
    }
}
