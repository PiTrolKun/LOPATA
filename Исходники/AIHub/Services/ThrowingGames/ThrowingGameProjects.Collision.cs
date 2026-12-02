using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Services.ProfessionalImages;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string CollisionOpenFailed = "ThrowingGames.Collision.OpenFailed";
    private const string CollisionSceneChanged = "ThrowingGames.Collision.SceneChanged";
    private const string CollisionInvalidData = "ThrowingGames.Collision.InvalidData";

    private sealed record CollisionSceneIdentity(string ProjectId, string SourceHash, ThrowingGameLayout Layout,
        ThrowingGameTerrainCamera Camera, string PerspectiveVariantId);

    internal Task<ThrowingGameCollisionScene> GetCollisionSceneAsync(ThrowingGameProject project, CancellationToken token) =>
        GetCurrentCollisionSceneAsync(project.Id, token);

    internal async Task<ThrowingGameTopCollisionSettings?> LoadTopCollisionAsync(ThrowingGameCollisionScene scene,
        ThrowingGameTerrainResult terrain, CancellationToken token)
    {
        if (!await IsCurrentCollisionSceneAsync(scene, ThrowingGamePerspective.Top, token)) return null;
        var (archivePath, receiptIdentity) = TerrainCollisionArchive(scene, terrain);
        using var archive = OpenCollisionAsset(archivePath);
        var key = await CollisionTerrainKeyAsync(archive, terrain.Scale, receiptIdentity, token);
        var path = Path.Combine(CollisionDirectory(scene), key + ".top");
        using var file = OpenCollisionDocument(path);
        if (file is null) return null;
        var document = ReadCollisionHeader<ThrowingGameTopCollisionSettings>(file, scene, key);
        if (!document.Value.IsValid || file.Position != file.Length || document.PayloadHash is not null)
            throw new InvalidDataException(CollisionInvalidData);
        return document.Value;
    }

    internal async Task SaveTopCollisionAsync(ThrowingGameCollisionScene scene, ThrowingGameTerrainResult terrain,
        ThrowingGameTopCollisionSettings settings, CancellationToken token)
    {
        if (!settings.IsValid) throw new ArgumentOutOfRangeException(nameof(settings), CollisionInvalidData);
        RequireCollisionView(scene, ThrowingGamePerspective.Top);
        var (archivePath, receiptIdentity) = TerrainCollisionArchive(scene, terrain);
        using var archive = OpenCollisionAsset(archivePath);
        using var overlay = OpenCollisionAsset(terrain.HeightPath);
        var key = await CollisionTerrainKeyAsync(archive, terrain.Scale, receiptIdentity, token);
        var provenance = CollisionProvenance(top: true, terrain.HeightPath);
        await SaveCollisionAsync(scene, directory => WriteCollisionDocument(Path.Combine(directory, key + ".top"),
            new CollisionDocument<ThrowingGameTopCollisionSettings>(CollisionIdentity(scene), key, settings, provenance, null),
            [], token), token);
    }

    internal async Task<ThrowingGameSideCollisionData?> LoadSideCollisionAsync(ThrowingGameCollisionScene scene,
        CancellationToken token)
    {
        if (!await IsCurrentCollisionSceneAsync(scene, ThrowingGamePerspective.Side, token)) return null;
        using var file = OpenCollisionDocument(Path.Combine(CollisionDirectory(scene), "masks.side"));
        if (file is null) return null;
        return await ReadSideCollisionAsync(file, scene, token);
    }

    private static async Task<ThrowingGameSideCollisionData> ReadSideCollisionAsync(FileStream file,
        ThrowingGameCollisionScene scene, CancellationToken token, bool allowSideMarkerChanges = false)
    {
        var document = ReadCollisionHeader<CollisionSideHeader>(file, scene, null, allowSideMarkerChanges: allowSideMarkerChanges);
        var value = document.Value;
        if (!ThrowingGameSideCollisionData.ValidSize(value.Width, value.Height) || value.Settings is not { IsValid: true }
            || (value.OverrideMasks & ~(FloorMask | ObstacleMask)) != 0)
            throw new InvalidDataException(CollisionInvalidData);
        var size = value.Width * value.Height;
        var packed = new byte[value.MaskCount * PackedMaskBytes(size)];
        if (file.Length - file.Position != packed.Length) throw new InvalidDataException(CollisionInvalidData);
        await file.ReadExactlyAsync(packed, token);
        if (document.PayloadHash != CollisionHash(packed)) throw new InvalidDataException(CollisionInvalidData);
        var settings = value.Settings with
        {
            Placement = value.Settings.Placement?.AfterMarkerChanges(document.Scene.Layout, scene.Layout)
        };
        var data = new ThrowingGameSideCollisionData(value.Width, value.Height,
            UnpackMask(packed, 0, size), UnpackMask(packed, 1, size), UnpackMask(packed, 2, size), settings,
            value.HasFloor ? UnpackMask(packed, 3, size) : null,
            value.HasObstacles ? UnpackMask(packed, value.MaskCount - 1, size) : null);
        return data.ValidOverrides(token) ? data : throw new InvalidDataException(CollisionInvalidData);
    }

    internal async Task SaveSideCollisionAsync(ThrowingGameCollisionScene scene, ThrowingGameSideCollisionData data,
        CancellationToken token)
    {
        RequireCollisionView(scene, ThrowingGamePerspective.Side);
        if (!ThrowingGameSideCollisionData.ValidSize(data.Width, data.Height) || data.Settings is not { IsValid: true })
            throw new ArgumentException(CollisionInvalidData, nameof(data));
        var overrideMasks = (byte)((data.FloorOverrides is null ? 0 : FloorMask)
            | (data.ObstacleOverrides is null ? 0 : ObstacleMask));
        var value = new CollisionSideHeader(data.Width, data.Height, data.Settings, overrideMasks);
        var packed = await Task.Run(() => PackMasks(data, value.MaskCount, token), token);
        var header = new CollisionDocument<CollisionSideHeader>(CollisionIdentity(scene), null, value,
            CollisionProvenance(top: false), CollisionHash(packed));
        await SaveCollisionAsync(scene, directory => WriteCollisionDocument(Path.Combine(directory, "masks.side"),
            header, packed, token), token);
    }

    private ThrowingGameCollisionScene ReadCollisionScene(string projectId)
    {
        var project = Load(projectId);
        var settings = project.WorldSettings;
        var view = settings.Perspective ?? throw new InvalidDataException(CollisionOpenFailed);
        var basis = GetWorldBasisPath(project) ?? throw new InvalidDataException(CollisionOpenFailed);
        var source = settings.ExpandWorld ? GetExpandedWorldImagePath(project) ?? basis : basis;
        if (settings.RefineWithAi && FindSceneRefinement(project, source) is { CurrentVersion: { } version } refinement)
            source = new ProfessionalImageStore(refinement.RootFolder).GetAssetPath(refinement, version);

        var selected = ActivePerspective(project);
        var variant = PerspectiveVariants(project).SingleOrDefault(item => item.Id == selected)
            ?? throw new InvalidDataException(CollisionOpenFailed);
        var camera = selected == OriginalPerspective
            ? new ThrowingGameTerrainCamera(view, view == ThrowingGamePerspective.Top ? 90 : null)
            : new ThrowingGameTerrainCamera(view, view == ThrowingGamePerspective.Top ? 90 - variant.Tilt.Degrees : variant.Tilt.Degrees,
                variant.FromAi, variant.Tilt.Horizontal, variant.Tilt.Vertical);
        return new(project.Id, Path.GetFullPath(source), string.Empty, project.WorldLayout, camera, selected);
    }

    private async Task<bool> IsCurrentCollisionSceneAsync(ThrowingGameCollisionScene scene, ThrowingGamePerspective view,
        CancellationToken token)
    {
        RequireCollisionView(scene, view);
        return await GetCurrentCollisionSceneAsync(scene.ProjectId, token) == scene;
    }

    private async Task<ThrowingGameCollisionScene> GetCurrentCollisionSceneAsync(string projectId,
        CancellationToken token)
    {
        var current = await Task.Run(() => ReadCollisionScene(projectId), token);
        using var source = OpenCollisionAsset(current.SourcePath);
        return current with { SourceHash = await HashCollisionAssetAsync(source, token) };
    }

    private async Task SaveCollisionAsync(ThrowingGameCollisionScene scene, Action<string> write, CancellationToken token)
    {
        using var source = OpenCollisionAsset(scene.SourcePath);
        if (await HashCollisionAssetAsync(source, token) != scene.SourceHash)
            throw new InvalidDataException(CollisionSceneChanged);
        await Task.Run(() =>
        {
            using var mutex = new Mutex(false, @"Local\LOPATA-ThrowingGameProject-" + scene.ProjectId);
            try
            {
                if (!mutex.WaitOne(TimeSpan.FromSeconds(10))) throw new IOException(CollisionOpenFailed);
            }
            catch (AbandonedMutexException) { /* Windows transferred ownership. */ }
            try
            {
                token.ThrowIfCancellationRequested();
                var current = ReadCollisionScene(scene.ProjectId);
                if (current != (scene with { SourceHash = string.Empty })) throw new InvalidDataException(CollisionSceneChanged);
                write(CollisionDirectory(scene));
            }
            finally { mutex.ReleaseMutex(); }
        }, token);
    }

    private static void RequireCollisionView(ThrowingGameCollisionScene scene, ThrowingGamePerspective view)
    {
        if (!IsProjectId(scene.ProjectId) || scene.Camera.View != view || !ValidateTerrainLayout(scene.Layout)
            || !Path.IsPathFullyQualified(scene.SourcePath) || scene.SourceHash.Length != 64
            || !scene.SourceHash.All(Uri.IsHexDigit)) throw new InvalidDataException(CollisionInvalidData);
    }

    private string CollisionDirectory(ThrowingGameCollisionScene scene)
    {
        var project = FindProjectFile(storage ?? ManagedWorkStorage.Current, scene.ProjectId);
        var directory = Path.Combine(Path.GetDirectoryName(project)!, "collision", CollisionKey(CollisionIdentity(scene)));
        SafeUpdatePath.RejectLinks(directory);
        return directory;
    }

    private static async Task<string> CollisionTerrainKeyAsync(Stream archive, ThrowingGameTerrainScale? scale,
        string receiptIdentity, CancellationToken token)
    {
        var archiveHash = await HashCollisionAssetAsync(archive, token);
        return CollisionKey(new { Scale = scale, ReceiptIdentity = receiptIdentity, ArchiveHash = archiveHash });
    }

    private (string Path, string ReceiptIdentity) TerrainCollisionArchive(ThrowingGameCollisionScene scene, ThrowingGameTerrainResult terrain)
    {
        if (terrain.ProjectId != scene.ProjectId || terrain.Layout != scene.Layout || terrain.Camera != scene.Camera
            || !SameRefinementPath(terrain.SourcePath, scene.SourcePath)) throw new InvalidDataException(CollisionSceneChanged);
        var relative = Path.GetRelativePath(TerrainDirectory(scene.ProjectId), terrain.HeightPath).Replace('\\', '/').Split('/');
        if (relative is not [var sceneDigest, var resultDigest, "height.png"] || !CollisionDigest(sceneDigest) || !CollisionDigest(resultDigest))
            throw new InvalidDataException(CollisionInvalidData);
        SafeUpdatePath.RejectLinks(terrain.HeightPath);
        return (ThrowingGameCollisionMesh.ArchivePath(terrain), sceneDigest + "/" + resultDigest);

        static bool CollisionDigest(string value) => value.Length == 64 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    }

    private static CollisionSceneIdentity CollisionIdentity(ThrowingGameCollisionScene scene) =>
        new(scene.ProjectId, scene.SourceHash, scene.Layout, scene.Camera, scene.PerspectiveVariantId);

    private static FileStream OpenCollisionAsset(string path)
    {
        SafeUpdatePath.RejectLinks(path);
        return new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
    }

    private static async Task<string> HashCollisionAssetAsync(Stream file, CancellationToken token) =>
        Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token));

    private static string CollisionHash(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static string CollisionKey<T>(T value) => CollisionHash(JsonSerializer.SerializeToUtf8Bytes(value, Json));
}
