using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string ProjectileKey = "projectile";
    private const string ProjectileTextureDirectory = "projectile-textures";

    internal static ThrowingGameProjectileSettings ReadProjectile(ThrowingGameProject project)
    {
        if (project.Scene[ProjectileKey] is not { } saved) return new();
        return saved.Deserialize<ThrowingGameProjectileSettings>(Json) is { IsValid: true } value
            && (value.Textures is null || ValidTextureNames(value.Textures))
            ? value with { Center = ThrowingGameProjectileCenterConstraint.Clamp(value.Center.ToPoint()) }
            : throw new InvalidDataException("ThrowingGames.Projectile.OpenFailed");
    }

    internal ThrowingGameProjectileTextures? ResolveProjectileTextures(ThrowingGameProject project,
        ThrowingGameProjectileSettings settings)
    {
        if (settings.Textures is not { } files) return null;
        if (!ValidTextureNames(files)) throw new InvalidDataException("ThrowingGames.Projectile.TextureFailed");
        var manifest = FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id);
        var metal = WorldImagePath(manifest, ProjectileTextureDirectory, files.Metal);
        var wood = WorldImagePath(manifest, ProjectileTextureDirectory, files.Wood);
        foreach (var path in new[] { metal, wood })
        {
            SafeUpdatePath.RejectLinks(path);
            if (!File.Exists(path)) throw new FileNotFoundException("ThrowingGames.Projectile.TextureFailed", path);
        }
        return new(metal, wood, files.Atlas);
    }

    internal ThrowingGameProject SaveProjectile(ThrowingGameProject project, ThrowingGameProjectileSettings settings,
        ThrowingGameProjectileTextures? imported = null)
    {
        if (!settings.IsValid) throw new InvalidDataException("ThrowingGames.Projectile.Invalid");
        settings = settings with { Center = ThrowingGameProjectileCenterConstraint.Clamp(settings.Center.ToPoint()) };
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
                SafeUpdatePath.RejectLinks(imported.Metal);
                SafeUpdatePath.RejectLinks(imported.Wood);
                settings = settings with
                {
                    Textures = new(
                        StoreWorldImage(manifest, imported.Metal, ProjectileTextureDirectory, ".png"),
                        StoreWorldImage(manifest, imported.Wood, ProjectileTextureDirectory, ".png"), imported.Atlas)
                };
            }
            if (settings.Textures is not null) ResolveProjectileTextures(current, settings);
            var updated = current with { Scene = (JsonObject)current.Scene.DeepClone() };
            updated.Scene[ProjectileKey] = JsonSerializer.SerializeToNode(settings, Json);
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }

    private static bool ValidTextureNames(ThrowingGameProjectileTextures files) =>
        files.Atlas is 0 or ThrowingGameProjectileAtlas.Version && ValidName(files.Metal) && ValidName(files.Wood);

    private static bool ValidName(string? name) => name is { Length: 68 } && name.EndsWith(".png", StringComparison.Ordinal)
        && name.Take(64).All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
}
