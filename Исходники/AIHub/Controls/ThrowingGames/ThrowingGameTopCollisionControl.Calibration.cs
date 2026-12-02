using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameTopCollisionControl
{
    internal async Task<ThrowingGameCollisionMesh?> GetCalibrationMeshAsync(CancellationToken token)
    {
        if (_terrain is not { } terrain) return null;
        var settings = Settings;
        if (CurrentMesh is { } mesh && _meshSettings == settings) return mesh;

        var heightmap = _heightmap;
        return await Task.Run(() => (heightmap ?? ThrowingGameCollisionMesh.Read(terrain, token))
            .Build(settings, token), token);
    }
}
