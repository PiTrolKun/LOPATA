using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string LauncherKey = "launcher";

    internal static ThrowingGameLauncherSettings ReadLauncher(ThrowingGameProject project)
    {
        if (project.Scene[LauncherKey] is not { } settings) return new();
        return settings.Deserialize<ThrowingGameLauncherSettings>(Json) is { IsValid: true } value
            ? value : throw new InvalidDataException("ThrowingGames.Launcher.Invalid");
    }

    internal ThrowingGameProject SaveLauncher(ThrowingGameProject project, ThrowingGameLauncherSettings settings)
    {
        if (!settings.IsValid) throw new InvalidDataException("ThrowingGames.Launcher.Invalid");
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
            var updated = current with { Scene = (JsonObject)current.Scene.DeepClone() };
            updated.Scene[LauncherKey] = JsonSerializer.SerializeToNode(settings, Json);
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally { mutex.ReleaseMutex(); }
    }
}
