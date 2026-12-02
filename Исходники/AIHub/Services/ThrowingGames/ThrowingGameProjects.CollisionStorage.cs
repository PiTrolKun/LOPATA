using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lopata.Updates;

namespace AIHub.Services.ThrowingGames;

internal sealed partial class ThrowingGameProjects
{
    private static ReadOnlySpan<byte> CollisionMagic => "LOPATAGUN-COLLISION/1\n"u8;
    private const byte FloorMask = 1;
    private const byte ObstacleMask = 2;

    private sealed record CollisionDocument<T>(CollisionSceneIdentity Scene, string? TerrainKey, T Value,
        OutputProvenance Provenance, string? PayloadHash) where T : class;

    private sealed record CollisionSideHeader(int Width, int Height, ThrowingGameSideCollisionSettings Settings,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] byte OverrideMasks = 0)
    {
        internal bool HasFloor => (OverrideMasks & FloorMask) != 0;
        internal bool HasObstacles => (OverrideMasks & ObstacleMask) != 0;
        internal int MaskCount => 3 + (HasFloor ? 1 : 0) + (HasObstacles ? 1 : 0);
    }

    private static FileStream? OpenCollisionDocument(string path)
    {
        SafeUpdatePath.RejectLinks(path);
        try { return new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static CollisionDocument<T> ReadCollisionHeader<T>(FileStream file, ThrowingGameCollisionScene scene,
        string? terrainKey, string? scenario = null, bool allowSideMarkerChanges = false) where T : class
    {
        Span<byte> prefix = stackalloc byte[CollisionMagic.Length + sizeof(int)];
        file.ReadExactly(prefix);
        if (!prefix[..CollisionMagic.Length].SequenceEqual(CollisionMagic))
            throw new InvalidDataException(CollisionInvalidData);
        var length = BinaryPrimitives.ReadInt32LittleEndian(prefix[CollisionMagic.Length..]);
        if (length is < 1 or > MaxFileBytes || length > file.Length - file.Position)
            throw new InvalidDataException(CollisionInvalidData);
        var header = new byte[length];
        file.ReadExactly(header);
        var document = JsonSerializer.Deserialize<CollisionDocument<T>>(header, Json);
        if (document?.Scene is not { } stored || document.Value is null || document.TerrainKey != terrainKey
            || document.Provenance is not { Program: "LOPATA", CreatedUtc: not null }
            || document.Provenance.Scenario != (scenario ?? CollisionScenario(scene.Camera.View == ThrowingGamePerspective.Top)))
            throw new InvalidDataException(CollisionInvalidData);
        var current = CollisionIdentity(scene);
        if (stored != current && (!allowSideMarkerChanges || !CompatibleSideMasks(stored, current)
            || Path.GetFileName(Path.GetDirectoryName(file.Name)) != CollisionKey(stored)))
            throw new InvalidDataException(CollisionInvalidData);
        return document;
    }

    private static void WriteCollisionDocument<T>(string path, CollisionDocument<T> document, byte[] payload,
        CancellationToken token) where T : class
    {
        var header = JsonSerializer.SerializeToUtf8Bytes(document, Json);
        if (header.Length > MaxFileBytes) throw new InvalidDataException(CollisionInvalidData);
        SafeUpdatePath.RejectLinks(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        WriteAtomic(path, file =>
        {
            Span<byte> length = stackalloc byte[sizeof(int)];
            BinaryPrimitives.WriteInt32LittleEndian(length, header.Length);
            file.Write(CollisionMagic);
            file.Write(length);
            file.Write(header);
            file.Write(payload);
            token.ThrowIfCancellationRequested();
        }, overwrite: true);
    }

    private static int PackedMaskBytes(int size) => (size + 7) / 8;

    private static byte[] PackMasks(ThrowingGameSideCollisionData data, int maskCount, CancellationToken token)
    {
        var size = data.Width * data.Height;
        var stride = PackedMaskBytes(size);
        var packed = new byte[maskCount * stride];
        if (!data.ValidOverrides(token)) throw new InvalidDataException(CollisionInvalidData);

        Pack(data.Foreground, 0);
        Pack(data.Middle, 1);
        Pack(data.Background, 2);
        if (data.FloorOverrides is { } floor) Pack(floor, 3);
        if (data.ObstacleOverrides is { } obstacle) Pack(obstacle, maskCount - 1);
        return packed;

        void Pack(byte[]? mask, int plane)
        {
            if (mask?.Length != size) throw new InvalidDataException(CollisionInvalidData);
            var offset = plane * stride;
            for (var i = 0; i < size; i++)
            {
                if ((i & 0xfff) == 0) token.ThrowIfCancellationRequested();
                var value = mask[i];
                if (value > 1) throw new InvalidDataException(CollisionInvalidData);
                packed[offset + i / 8] |= (byte)(value << (i % 8));
            }
        }
    }

    private static byte[] UnpackMask(byte[] packed, int plane, int size)
    {
        var mask = new byte[size];
        var offset = plane * PackedMaskBytes(size);
        for (var i = 0; i < size; i++) mask[i] = (byte)((packed[offset + i / 8] >> (i % 8)) & 1);
        return mask;
    }

    private static string CollisionScenario(bool top) => top ? "throwing-games/collision/top" : "throwing-games/collision/side";

    private static OutputProvenance CollisionProvenance(bool top, string? terrainHeightPath = null)
    {
        var record = terrainHeightPath is not null && PngTextMetadata.Read(terrainHeightPath).TryGetValue("LOPATA.Provenance", out var json)
            ? JsonSerializer.Deserialize<OutputProvenance>(json) : null;
        var now = DateTimeOffset.UtcNow;
        var result = new OutputProvenance
        {
            Scenario = CollisionScenario(top), CreatedUtc = now, ExportedUtc = now,
            ModelHistory = record?.ModelHistory ?? (top ? "unknown" : "not-applicable"), Models = record?.Models ?? []
        };
        _ = result.Json();
        return result;
    }
}
