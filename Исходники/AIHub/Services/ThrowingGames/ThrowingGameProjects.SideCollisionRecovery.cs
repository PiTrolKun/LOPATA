using System.IO;
using System.Text.Json;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    internal async Task<ThrowingGameSideCollisionData?> LoadCompatibleSideCollisionAsync(ThrowingGameCollisionScene scene,
        CancellationToken token)
    {
        if (!await IsCurrentCollisionSceneAsync(scene, ThrowingGamePerspective.Side, token)) return null;
        var exact = CollisionDirectory(scene);
        var root = Path.GetDirectoryName(exact)!;
        if (!Directory.Exists(root)) return null;

        var candidates = Directory.EnumerateDirectories(root)
            .Where(directory => directory != exact && Path.GetFileName(directory) is { Length: 64 } name && name.All(Uri.IsHexDigit))
            .Select(directory => Path.Combine(directory, "masks.side"))
            .OrderByDescending(File.GetLastWriteTimeUtc);
        foreach (var path in candidates)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var file = OpenCollisionDocument(path);
                if (file is not null) return await ReadSideCollisionAsync(file, scene, token, allowSideMarkerChanges: true);
            }
            catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
            {
                // Older candidates may belong to a different frame or fail the original integrity checks.
            }
        }
        return null;
    }

    private static bool CompatibleSideMasks(CollisionSceneIdentity saved, CollisionSceneIdentity current) =>
        current.Camera.View == ThrowingGamePerspective.Side && saved.Layout is { } layout
        && (saved with { Layout = current.Layout }) == current
        && (layout.ViewX, layout.ViewY, layout.ViewWidth, layout.ViewHeight)
            == (current.Layout.ViewX, current.Layout.ViewY, current.Layout.ViewWidth, current.Layout.ViewHeight);
}
