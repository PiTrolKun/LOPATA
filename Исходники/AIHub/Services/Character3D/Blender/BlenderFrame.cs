using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AIHub.Services.Character3D;

/// <summary>Evaluated triangles in world metres (Z up). Never accepts paths, Python or a .blend file.</summary>
internal sealed record BlenderFrame(byte[] Bytes, int Width, int Height, bool Transparent, int Samples, string Digest)
{
    internal static BlenderFrame Parse(string json, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        const int maxBytes = 64 * 1024 * 1024;
        if (string.IsNullOrWhiteSpace(json) || json.Length > maxBytes || Encoding.UTF8.GetByteCount(json) > maxBytes)
            throw Invalid();
        var bytes = Encoding.UTF8.GetBytes(json);
        try
        {
            using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 10, AllowDuplicateProperties = false });
            var scene = doc.RootElement;
            if (scene.GetProperty("version").GetInt32() != 1) throw Invalid();
            var width = scene.GetProperty("width").GetInt32();
            var height = scene.GetProperty("height").GetInt32();
            var samples = scene.TryGetProperty("samples", out var count) ? count.GetInt32() : 12;
            var transparent = scene.TryGetProperty("transparent", out var alpha) && alpha.GetBoolean();
            if (width is < 16 or > 8192 || height is < 16 or > 8192 || width * height > 16_777_216 ||
                samples is < 1 or > 256) throw Invalid();
            if (scene.TryGetProperty("background", out var background)) Color(background);
            var camera = scene.GetProperty("camera");
            Vector(camera.GetProperty("position"));
            Vector(camera.GetProperty("target"));
            if (camera.TryGetProperty("up", out var up)) Vector(up);
            switch (camera.GetProperty("projection").GetString())
            {
                case "perspective": Number(camera.GetProperty("fovY"), 1, 170); break;
                case "orthographic": Number(camera.GetProperty("orthoHeight"), .001, 10_000); break;
                default: throw Invalid();
            }
            if (camera.TryGetProperty("near", out var near)) Number(near, .0001, 1000);
            if (camera.TryGetProperty("far", out var far)) Number(far, .0001, 100_000);
            if (scene.TryGetProperty("lights", out var lights))
            {
                if (lights.GetArrayLength() > 16) throw Invalid();
                foreach (var light in lights.EnumerateArray())
                {
                    Vector(light.GetProperty("position"));
                    if (light.TryGetProperty("target", out var target)) Vector(target);
                    if (light.TryGetProperty("color", out var c)) Color(c);
                    if (light.TryGetProperty("size", out var size)) Number(size, .001, 1000);
                    Number(light.GetProperty("power"), 0, 100_000);
                }
            }

            var parts = scene.GetProperty("meshes");
            if (parts.GetArrayLength() is < 1 or > 512) throw Invalid();
            int vertices = 0, triangles = 0, materials = 0;
            foreach (var mesh in parts.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var coords = mesh.GetProperty("positions");
                var indices = mesh.GetProperty("indices");
                int n = coords.GetArrayLength(), m = indices.GetArrayLength();
                if (n < 9 || n % 3 != 0 || m < 3 || m % 3 != 0 ||
                    (vertices += n / 3) > 1_000_000 || (triangles += m / 3) > 2_000_000) throw Invalid();
                foreach (var v in coords.EnumerateArray()) Number(v, -10_000, 10_000);
                Indices(indices, n / 3);
                if (mesh.TryGetProperty("smooth", out var smooth)) _ = smooth.GetBoolean();
                var paletteCount = 1;
                var faceTint = false;
                if (mesh.TryGetProperty("materials", out var palette))
                {
                    paletteCount = palette.GetArrayLength();
                    if (paletteCount is < 1 or > 256) throw Invalid();
                    foreach (var material in palette.EnumerateArray()) faceTint |= Material(material);
                }
                else faceTint = Material(mesh);
                if (mesh.TryGetProperty("colors", out var colors) != faceTint) throw Invalid();
                if (faceTint)
                {
                    if (colors.GetArrayLength() != n) throw Invalid();
                    foreach (var channel in colors.EnumerateArray()) Number(channel, 0, 1);
                }
                if ((materials += paletteCount) > 2048) throw Invalid();
                if (mesh.TryGetProperty("materialIndices", out var faces))
                {
                    if (faces.GetArrayLength() != m / 3) throw Invalid();
                    Indices(faces, paletteCount);
                }
                else if (paletteCount > 1) throw Invalid();
            }

            return new(bytes, width, height, transparent, samples, Convert.ToHexStringLower(SHA256.HashData(bytes)));
        }
        catch (Exception ex) when (ex is KeyNotFoundException or JsonException or InvalidOperationException or FormatException)
        { throw new InvalidDataException("Character3D.InvalidFrame", ex); }
    }

    private static void Vector(JsonElement values)
    {
        if (values.GetArrayLength() != 3) throw Invalid();
        foreach (var value in values.EnumerateArray()) Number(value, -10_000, 10_000);
    }

    private static void Number(JsonElement node, double minimum, double maximum)
    {
        var value = node.GetDouble();
        if (!double.IsFinite(value) || value < minimum || value > maximum) throw Invalid();
    }

    private static void Indices(JsonElement values, int count)
    {
        foreach (var value in values.EnumerateArray())
            if (!value.TryGetInt32(out var i) || i < 0 || i >= count) throw Invalid();
    }

    private static bool Material(JsonElement material)
    {
        var color = material.GetProperty("color");
        Color(color);
        if (material.TryGetProperty("metalness", out var metal)) Number(metal, 0, 1);
        if (material.TryGetProperty("roughness", out var rough)) Number(rough, 0, 1);
        var tinted = material.TryGetProperty("faceTint", out var faceTint) && faceTint.GetBoolean();
        if (tinted && !string.Equals(color.GetString(), "#ffffff", StringComparison.OrdinalIgnoreCase)) throw Invalid();
        return tinted;
    }

    private static void Color(JsonElement node)
    {
        if (node.GetString() is not { Length: 7 } color || color[0] != '#' || !color.Skip(1).All(Uri.IsHexDigit))
            throw Invalid();
    }

    private static InvalidDataException Invalid() => new("Character3D.InvalidFrame");
}
