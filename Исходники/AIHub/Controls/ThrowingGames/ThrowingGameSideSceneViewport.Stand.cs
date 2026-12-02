using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Services.ThrowingGames;
using Point = System.Windows.Point;

namespace AIHub.Controls.ThrowingGames;

internal sealed partial class ThrowingGameSideSceneViewport
{
    private readonly List<StandModel> _standModels = [];
    private readonly Dictionary<GeometryModel3D, int> _standMeshes = [];
    private Action<ThrowingGameZonePoint?, int?>? _standPicked;
    private readonly record struct StandModel(ThrowingGameStandPartModel Part, Model3DGroup Visual);

    internal void EnableStandPlacement(Action<ThrowingGameZonePoint?, int?> picked)
    {
        _standPicked = picked;
        _viewport.IsHitTestVisible = true;
    }

    internal void TopStandView()
    {
        _yaw = 0;
        _pitch = Math.PI / 2;
        _zoom = 1;
        UpdateCamera();
    }

    internal void SetStandParts(ThrowingGameStandInstance[] instances, Func<string, BitmapSource?> resolveTexture,
        double units, int selected)
    {
        var existing = _standModels.ToDictionary(item => item.Part.Id);
        var textures = new Dictionary<string, Material>(StringComparer.Ordinal);
        _standModels.Clear();
        _standMeshes.Clear();
        for (var index = 0; index < instances.Length; index++)
        {
            var instance = instances[index];
            if (!existing.TryGetValue(instance.Placement.Id, out var item) || item.Part.Part != instance.Part)
            {
                var part = new ThrowingGameStandPartModel(instance, resolveTexture, textures);
                item = new(part, new Model3DGroup { Children = { part.Visual }, Transform = new ScaleTransform3D(units, units, units) });
            }
            item.Part.UpdatePose(instance.Pose);
            item.Part.Select(index == selected);
            _standModels.Add(item);
            foreach (var mesh in item.Part.Meshes) _standMeshes.Add(mesh, index);
        }
        RefreshPlacementSorting();
    }

    internal void UpdateStandParts(IReadOnlyList<Matrix3D> poses)
    {
        for (var index = 0; index < _standModels.Count; index++) _standModels[index].Part.UpdatePose(poses[index]);
        if (_standModels.Count > 0) RefreshPlacementSorting();
    }

    internal void SelectStandPart(int selected)
    {
        for (var index = 0; index < _standModels.Count; index++) _standModels[index].Part.Select(index == selected);
    }

    private void PickStand(Point cursor)
    {
        if (_assembly?.Ground is not { } floor || _ground.Geometry is not MeshGeometry3D mesh
            || !new Rect(_viewport.RenderSize).Contains(cursor)) return;
        RayMeshGeometry3DHitTestResult? nearestFloor = null;
        var partDistance = double.PositiveInfinity;
        int? partIndex = null;
        VisualTreeHelper.HitTest(_viewport, null, result =>
        {
            if (result is not RayMeshGeometry3DHitTestResult hit) return HitTestResultBehavior.Continue;
            if (ReferenceEquals(hit.ModelHit, _ground)
                && (nearestFloor is null || hit.DistanceToRayOrigin < nearestFloor.DistanceToRayOrigin)) nearestFloor = hit;
            else if (hit.ModelHit is GeometryModel3D geometry && _standMeshes.TryGetValue(geometry, out var index)
                && hit.DistanceToRayOrigin < partDistance)
            {
                partIndex = index;
                partDistance = hit.DistanceToRayOrigin;
            }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(cursor));
        ThrowingGameZonePoint? point = null;
        if (nearestFloor is { } hit)
        {
            if (partDistance > hit.DistanceToRayOrigin + 1e-6) partIndex = null;
            var a = mesh.TextureCoordinates[hit.VertexIndex1];
            var b = mesh.TextureCoordinates[hit.VertexIndex2];
            var c = mesh.TextureCoordinates[hit.VertexIndex3];
            var u = Math.Clamp(a.X * hit.VertexWeight1 + b.X * hit.VertexWeight2 + c.X * hit.VertexWeight3, 0, 1);
            var v = Math.Clamp(a.Y * hit.VertexWeight1 + b.Y * hit.VertexWeight2 + c.Y * hit.VertexWeight3, 0, 1);
            point = new(floor.X1 + (floor.X2 - floor.X1) * u, v);
        }
        _standPicked?.Invoke(point, partIndex);
    }
}
