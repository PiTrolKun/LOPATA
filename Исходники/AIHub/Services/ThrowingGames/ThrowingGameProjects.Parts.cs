using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string PartsKey = "parts";
    private const string PartTextures = "part-textures";
    private const string PartTextureError = "ThrowingGames.Parts.TextureFailed";
    private static readonly JsonSerializerOptions PartJson = new(Json)
    {
        Converters = { new JsonStringEnumConverter<ThrowingGamePartShape>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    internal static ThrowingGamePart[] ReadParts(ThrowingGameProject project)
    {
        if (project.Scene[PartsKey] is not { } settings) return [];
        try
        {
            return settings.Deserialize<ThrowingGamePart[]>(PartJson) is { } parts && ThrowingGamePart.AreValid(parts)
                ? parts : throw new InvalidDataException("ThrowingGames.Parts.Invalid");
        }
        catch (JsonException error)
        {
            throw new InvalidDataException("ThrowingGames.Parts.Invalid", error);
        }
    }

    internal static string InspectPartTexture(string path)
    {
        try
        {
            SafeUpdatePath.RejectLinks(path);
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var extension = ReadImageExtension(file);
            // Read the original through the same decoder as the preview. Keep its bytes locked while deriving the key.
            _ = ThrowingGamePerspectiveRaster.ReadImage(path, 64);
            return Convert.ToHexStringLower(SHA256.HashData(file)) + extension;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or FormatException or NotSupportedException or InvalidOperationException)
        {
            throw new InvalidDataException(PartTextureError, error);
        }
    }

    internal string ResolvePartTexture(ThrowingGameProject project, string name) =>
        ResolvePartTextureFile(FindProjectFile(storage ?? ManagedWorkStorage.Current, project.Id), name);

    internal ThrowingGameProject SaveParts(ThrowingGameProject project, ThrowingGamePart[] parts,
        IReadOnlyDictionary<string, string>? imported = null, double? maximumPartSize = null)
    {
        if (!ThrowingGamePart.AreValid(parts)) throw new InvalidDataException("ThrowingGames.Parts.Invalid");
        if (maximumPartSize is { } maximum && (!double.IsFinite(maximum) || maximum <= 0
            || parts.Any(part => !ThrowingGamePartSizing.Fits(part, maximum))))
            throw new InvalidDataException("ThrowingGames.Parts.SizeExceeded");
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
            foreach (var name in parts.SelectMany(part => part.Primitives).Select(primitive => primitive.TextureFile)
                         .OfType<string>().Distinct(StringComparer.Ordinal))
            {
                if (imported?.TryGetValue(name, out var source) == true) StorePartTexture(manifest, name, source);
                ResolvePartTextureFile(manifest, name);
            }
            var updated = current with { Scene = (JsonObject)current.Scene.DeepClone() };
            if (parts.Length == 0) updated.Scene.Remove(PartsKey);
            else updated.Scene[PartsKey] = JsonSerializer.SerializeToNode(parts, PartJson);
            SaveManifest(manifest, updated, overwrite: true);
            return updated;
        }
        finally { mutex.ReleaseMutex(); }
    }

    private static void StorePartTexture(string manifest, string name, string source)
    {
        if (InspectPartTexture(source) != name) throw new InvalidDataException(PartTextureError);
        try
        {
            SafeUpdatePath.RejectLinks(source);
            StoreWorldImage(manifest, source, PartTextures, expectedName: name);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            throw new InvalidDataException(PartTextureError, error);
        }
    }

    private static string ResolvePartTextureFile(string manifest, string name)
    {
        if (!ThrowingGamePartPrimitive.IsTextureFile(name)) throw new InvalidDataException(PartTextureError);
        var path = WorldImagePath(manifest, PartTextures, name);
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path)) throw new FileNotFoundException(PartTextureError, path);
        return path;
    }
}
