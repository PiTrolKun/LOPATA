using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string CameraKey = "throwCamera";
    private const string SideCameraKey = "sideThrowCamera";

    internal static ThrowingGameCameraSettings? ReadCamera(ThrowingGameProject project, bool side = false)
    {
        if (project.Scene[side ? SideCameraKey : CameraKey] is not { } settings) return null;
        return settings.Deserialize<ThrowingGameCameraSettings>(Json) is { IsValid: true } result
            ? result : throw new InvalidDataException("ThrowingGames.Camera.Invalid");
    }

    internal ThrowingGameProject SaveCamera(ThrowingGameProject project, ThrowingGameCameraSettings camera, bool side = false)
    {
        if (!camera.IsValid) throw new InvalidDataException("ThrowingGames.Camera.Invalid");
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
        using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProject-" + project.Id);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException("Проект занят.");
        }
        catch (AbandonedMutexException) { /* Windows transferred ownership. */ }
        try
        {
            var current = ReadProject(project.Id, manifest);
            if (camera.AimId is { } aim && !ReadStandPlacements(current, side).Any(item => item.Id == aim))
                camera = camera with { AimId = null };
            var updated = current with { Scene = (JsonObject)current.Scene.DeepClone() };
            updated.Scene[side ? SideCameraKey : CameraKey] = JsonSerializer.SerializeToNode(camera, Json);
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally { mutex.ReleaseMutex(); }
    }
}
