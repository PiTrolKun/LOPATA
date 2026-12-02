using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;

namespace AIHub.Controls.ThrowingGames;

internal sealed class ThrowingGameStandPartModel
{
    private static readonly Material Highlight = ThrowingGameLauncherRig.Surface(255, 190, 71, 23);
    private readonly Model3DGroup _geometry = new();
    private readonly Model3DGroup _outline = new();
    private readonly MatrixTransform3D _pose;

    internal ThrowingGameStandPartModel(ThrowingGameStandInstance instance, Func<string, BitmapSource?> resolveTexture,
        Dictionary<string, Material> textures)
    {
        Id = instance.Placement.Id;
        Part = instance.Part;
        _pose = new(instance.Pose);
        foreach (var primitive in Part.Primitives)
        {
            var material = ThrowingGamePartViewport.Surface(primitive.Shape);
            if (primitive.TextureFile is { } file)
            {
                if (!textures.TryGetValue(file, out var loaded) && resolveTexture(file) is { } image)
                {
                    loaded = ThrowingGamePartViewport.TextureSurface(image);
                    textures.Add(file, loaded);
                }
                if (loaded is not null) material = loaded;
            }

            var mesh = ThrowingGamePartMesh.Geometry(primitive.Shape, primitive.TexturePerFace);
            _geometry.Children.Add(new GeometryModel3D(mesh, material)
            {
                Transform = new MatrixTransform3D(ThrowingGamePartMesh.Transform(primitive))
            });
        }
        _geometry.Freeze();
        Visual = new() { Transform = _pose, Children = { _geometry, _outline } };
    }

    internal Guid Id { get; }
    internal ThrowingGamePart Part { get; }
    internal Model3DGroup Visual { get; }
    internal IEnumerable<GeometryModel3D> Meshes => _geometry.Children.OfType<GeometryModel3D>();

    internal void UpdatePose(Matrix3D pose) => _pose.Matrix = pose;

    internal void Select(bool selected)
    {
        if (selected == (_outline.Children.Count > 0)) return;
        _outline.Children.Clear();
        if (!selected || _geometry.Bounds.IsEmpty) return;
        var bounds = _geometry.Bounds;
        var span = Math.Max(bounds.SizeX, Math.Max(bounds.SizeY, bounds.SizeZ));
        var radius = Math.Clamp(.009 * span, .0005, .012);
        var corners = new Point3D[8];
        for (var index = 0; index < corners.Length; index++)
        {
            corners[index] = new(
                bounds.X + (index & 1) * bounds.SizeX,
                bounds.Y + ((index >> 1) & 1) * bounds.SizeY,
                bounds.Z + ((index >> 2) & 1) * bounds.SizeZ);
        }
        for (var index = 0; index < corners.Length; index++)
            for (var axis = 1; axis <= 4; axis *= 2)
                if ((index & axis) == 0)
                    _outline.Children.Add(ThrowingGameLauncherRig.Rod(corners[index], corners[index | axis], radius, Highlight));
    }
}
