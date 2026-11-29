using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using AIHub.Services.ImageLayers;
using Lopata.Updates;
using Rectangle = System.Drawing.Rectangle;

namespace AIHub.Services.ProfessionalImages;

internal sealed partial class ProfessionalImageStore
{
    private const int MaskHeaderLength = sizeof(int) * 2;

    internal ProfessionalImageRegion SaveMask(ProfessionalImageProject project, int width, int height, LayerMask mask)
    {
        if (mask.Length != CanvasLength(width, height) || !mask.Any)
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");

        var bounds = mask.Bounds(width);
        var data = new byte[MaskHeaderLength + (mask.Length + 7) / 8];
        BinaryPrimitives.WriteInt32LittleEndian(data, width);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(sizeof(int)), height);
        mask.Pack().CopyTo(data, MaskHeaderLength);
        var hash = Convert.ToHexStringLower(SHA256.HashData(data));
        var region = new ProfessionalImageRegion(bounds.X, bounds.Y, bounds.Width, bounds.Height, hash);
        var file = MaskPath(project, hash);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        SafeUpdatePath.RejectLinks(file);
        try
        {
            if (!File.Exists(file))
            {
                WriteAtomically(file, data, replace: false);
                return region;
            }
        }
        catch (IOException) when (File.Exists(file)) { }

        // Another attempt may already have stored the same mask.
        _ = ReadMask(project, region, width, height);
        return region;
    }

    internal LayerMask ReadMask(ProfessionalImageProject project, ProfessionalImageRegion region, int width, int height)
    {
        var length = CanvasLength(width, height);
        if (!region.Fits(width, height)) throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        if (region.MaskSha256 is not { } hash)
            return LayerMask.Area(width, height, RectangleFor(region));
        if (!IsMaskHash(hash)) throw new InvalidDataException("ProfessionalImages.InvalidRegion");

        // The dimensions are part of the hash so the same packed bytes cannot be replayed on a different grid.
        var path = MaskPath(project, hash);
        var data = new byte[MaskHeaderLength + (length + 7) / 8];
        try
        {
            using var stream = OpenRead(path);
            if (stream.Length != data.Length) throw new InvalidDataException("ProfessionalImages.AssetChanged");
            stream.ReadExactly(data);
        }
        catch (IOException error)
        {
            throw new InvalidDataException("ProfessionalImages.AssetChanged", error);
        }

        if (BinaryPrimitives.ReadInt32LittleEndian(data) != width ||
            BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(sizeof(int))) != height ||
            Convert.ToHexStringLower(SHA256.HashData(data)) != hash)
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        var mask = LayerMask.Unpack(data[MaskHeaderLength..], length);
        if (mask.Bounds(width) != RectangleFor(region))
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        return mask;
    }

    private void ValidateStoredSelection(ProfessionalImageProject project, ProfessionalImageAsset? asset, ProfessionalImageRegion? region)
    {
        ValidateSelection(asset, region);
        if (asset is not null && region?.MaskSha256 is not null)
            _ = ReadMask(project, region, asset.Width, asset.Height);
    }

    private static Rectangle RectangleFor(ProfessionalImageRegion region) => new(region.X, region.Y, region.Width, region.Height);

    private static int CanvasLength(int width, int height)
    {
        if (width < 1 || height < 1 || (long)width * height > LayerSource.MaxPixels)
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        return width * height;
    }

    private static bool IsMaskHash(string value) => value.Length == 64 &&
        value.All(character => character is >= 'a' and <= 'f' or >= '0' and <= '9');

    private static string MaskPath(ProfessionalImageProject project, string hash)
    {
        var path = Path.Combine(project.RootFolder, "masks", hash + ".bits");
        SafeUpdatePath.RejectLinks(path);
        return path;
    }
}
