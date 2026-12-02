using System.IO;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private const string CalibrationFileName = "object-orientation.calibration";

    internal async Task<ThrowingGameCalibrationPose?> LoadCalibrationAsync(ThrowingGameCollisionScene scene,
        CancellationToken token)
    {
        RequireCalibrationScene(scene);
        if (await GetCurrentCollisionSceneAsync(scene.ProjectId, token) != scene) return null;
        token.ThrowIfCancellationRequested();

        using var file = OpenCollisionDocument(Path.Combine(CollisionDirectory(scene), CalibrationFileName));
        if (file is null) return null;
        var document = ReadCollisionHeader<ThrowingGameCalibrationPose>(file, scene, null);
        if (!document.Value.IsValid || document.PayloadHash is not null || file.Position != file.Length)
            throw new InvalidDataException(CollisionInvalidData);
        return document.Value;
    }

    internal async Task SaveCalibrationAsync(ThrowingGameCollisionScene scene, ThrowingGameCalibrationPose pose,
        CancellationToken token)
    {
        RequireCalibrationScene(scene);
        ArgumentNullException.ThrowIfNull(pose);
        if (!pose.IsValid) throw new ArgumentOutOfRangeException(nameof(pose), CollisionInvalidData);

        var provenance = CollisionProvenance(top: scene.Camera.View == ThrowingGamePerspective.Top)
            with { ModelHistory = "not-applicable" };
        var document = new CollisionDocument<ThrowingGameCalibrationPose>(CollisionIdentity(scene), null, pose,
            provenance, null);
        await SaveCollisionAsync(scene, directory => WriteCollisionDocument(Path.Combine(directory, CalibrationFileName),
            document, [], token), token);
    }

    private static void RequireCalibrationScene(ThrowingGameCollisionScene scene)
    {
        var view = scene.Camera.View;
        if (view is not (ThrowingGamePerspective.Top or ThrowingGamePerspective.Side))
            throw new InvalidDataException(CollisionInvalidData);
        RequireCollisionView(scene, view);
    }
}
