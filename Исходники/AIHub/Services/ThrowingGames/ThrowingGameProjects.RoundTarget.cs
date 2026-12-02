using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string RoundTargetKey = "roundTarget";
    private const string RoundTargetFaces = "round-target-faces";

    internal static ThrowingGameRoundTargetSettings ReadRoundTarget(ThrowingGameProject project) =>
        project.Scene[RoundTargetKey] is not { } settings ? new()
            : settings.Deserialize<ThrowingGameRoundTargetSettings>(Json) is { IsValid: true } value ? value
            : throw new InvalidDataException("ThrowingGames.RoundTarget.Invalid");

    internal string? ResolveRoundTargetFace(ThrowingGameProject project, ThrowingGameRoundTargetSettings settings)
    {
        if (settings.FaceFile is not { } name) return null;
        if (!ThrowingGameRoundTargetSettings.IsFaceFile(name)) throw new InvalidDataException("ThrowingGames.RoundTarget.LoadFailed");
        var path = WorldImagePath(FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id), RoundTargetFaces, name);
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path)) throw new FileNotFoundException("ThrowingGames.RoundTarget.LoadFailed", path);
        return path;
    }

    internal ThrowingGameProject SaveRoundTarget(ThrowingGameProject project, ThrowingGameRoundTargetSettings settings,
        string? imported = null)
    {
        if (!settings.IsValid) throw new InvalidDataException("ThrowingGames.RoundTarget.Invalid");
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
            if (imported is not null)
            {
                SafeUpdatePath.RejectLinks(imported);
                settings = settings with { FaceFile = StoreWorldImage(manifest, imported, RoundTargetFaces) };
            }
            ResolveRoundTargetFace(current, settings);
            var updated = current with { Scene = (JsonObject)current.Scene.DeepClone() };
            updated.Scene[RoundTargetKey] = JsonSerializer.SerializeToNode(settings, Json);
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally { mutex.ReleaseMutex(); }
    }
}
