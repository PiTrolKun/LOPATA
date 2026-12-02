using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string CannonKey = "cannon";

    internal static ThrowingGameCannonSettings? ReadCannon(ThrowingGameProject project)
    {
        if (project.Scene[CannonKey] is not { } settings) return null;
        return settings.Deserialize<ThrowingGameCannonSettings>(Json) is { IsValid: true } result
            ? result : throw new InvalidDataException("ThrowingGames.Cannon.Invalid");
    }

    internal ThrowingGameProject SaveCannon(ThrowingGameProject project, ThrowingGameCannonSettings settings)
    {
        if (!settings.IsValid) throw new InvalidDataException("ThrowingGames.Cannon.Invalid");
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
            updated.Scene[CannonKey] = JsonSerializer.SerializeToNode(settings, Json);
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally { mutex.ReleaseMutex(); }
    }
}
