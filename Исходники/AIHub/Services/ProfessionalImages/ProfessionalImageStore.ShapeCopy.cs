using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Services.CharacterCards;
using AIHub.Services.ImageLayers;
using Lopata.Updates;

namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    // An approved PNG already meets the raster format. Preserve its bytes, including alpha and metadata.
    // Publish the pointer only after both the asset and its new document have been written.
    internal ProfessionalImageProject CreateShapeCopy(string name, string modelId, byte[] png, CardShapeOrigin origin)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!origin.IsValid || !png.AsSpan().StartsWith(new byte[] { 137,80,78,71,13,10,26,10 }) ||
            !string.Equals(Convert.ToHexString(SHA256.HashData(png)), origin.ImageSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Cards.ImageInvalid");
        var source = LayerSource.Load("3D.png", png);
        var asset = new ProfessionalImageAsset(origin.ImageSha256.ToLowerInvariant(), source.Width, source.Height);
        var now = DateTimeOffset.UtcNow;
        var version = new ProfessionalImageVersion(NewId(), null, name, now, asset) { ShapeOrigin = origin };
        var id = NewId();
        var document = new ProfessionalImageDocument(Schema, 0, id, name.Trim(), modelId, now, now, version.Id,
            [version], [], [], [], new(StringComparer.Ordinal), null);
        Validate(document);
        var folder = Path.Combine(_root, id);
        var project = new ProfessionalImageProject(folder, document);
        var path = AssetPath(project, asset);
        SafeUpdatePath.RejectLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAtomically(path, png, replace: false);
        CheckedAssetPath(project, asset);
        WriteAtomically(Path.Combine(folder, DocumentFile), JsonSerializer.SerializeToUtf8Bytes(document, Json), replace: false);
        SetCurrentProject(folder);
        return Open(folder, makeCurrent: false);
    }
}
