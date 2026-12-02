using System.IO;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string ObjectZonesFile = "object.zones";
    private const string ObjectZonesScenario = "throwing-games/object-zones";

    internal async Task<ThrowingGameObjectZones?> LoadObjectZonesAsync(ThrowingGameCollisionScene scene, CancellationToken token)
    {
        RequireObjectZonesScene(scene);
        if (await GetCurrentCollisionSceneAsync(scene.ProjectId, token) != scene) return null;
        token.ThrowIfCancellationRequested();
        using var file = OpenCollisionDocument(Path.Combine(CollisionDirectory(scene), ObjectZonesFile));
        if (file is null) return null;
        var document = ReadCollisionHeader<ThrowingGameObjectZones>(file, scene, null, ObjectZonesScenario);
        if (!document.Value.IsValid || document.PayloadHash is not null || file.Position != file.Length)
            throw new InvalidDataException(CollisionInvalidData);
        return document.Value;
    }

    internal async Task SaveObjectZonesAsync(ThrowingGameCollisionScene scene, ThrowingGameObjectZones zones,
        CancellationToken token)
    {
        RequireObjectZonesScene(scene);
        ArgumentNullException.ThrowIfNull(zones);
        if (zones.Zones is not { Length: <= 3 } source)
            throw new ArgumentOutOfRangeException(nameof(zones), CollisionInvalidData);
        var savedZones = source.ToArray();
        for (var index = 0; index < savedZones.Length; index++)
        {
            if (savedZones[index] is not { Vertices: { Length: <= ThrowingGameObjectZone.MaximumVertices } vertices } zone)
                throw new ArgumentOutOfRangeException(nameof(zones), CollisionInvalidData);
            savedZones[index] = zone with { Vertices = [.. vertices] };
        }
        var snapshot = new ThrowingGameObjectZones(savedZones);
        if (!snapshot.IsValid) throw new ArgumentOutOfRangeException(nameof(zones), CollisionInvalidData);
        var now = DateTimeOffset.UtcNow;
        var provenance = new OutputProvenance { Scenario = ObjectZonesScenario, CreatedUtc = now, ExportedUtc = now };
        var document = new CollisionDocument<ThrowingGameObjectZones>(CollisionIdentity(scene), null, snapshot, provenance, null);
        await SaveCollisionAsync(scene, directory => WriteCollisionDocument(Path.Combine(directory, ObjectZonesFile),
            document, [], token), token);
    }

    private static void RequireObjectZonesScene(ThrowingGameCollisionScene scene)
    {
        var view = scene.Camera.View;
        if (view is not (ThrowingGamePerspective.Side or ThrowingGamePerspective.Top))
            throw new InvalidDataException(CollisionInvalidData);
        RequireCollisionView(scene, view);
    }
}
