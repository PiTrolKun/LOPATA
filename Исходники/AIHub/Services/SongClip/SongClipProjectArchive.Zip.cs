using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AIHub.Services.SongClip;

internal sealed partial class SongClipProjectArchive
{
    private static bool IsHash(string? value) => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
    private static string Digest(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    private static bool SceneName(string name) =>
        Regex.IsMatch(name, @"\Aprogress/[0-9]{6}\.mp4\z", RegexOptions.CultureInvariant);

    private static readonly Regex LocalPath = new(
        @"(?:\b[a-zA-Z]:[\\/]|\\\\[^\\]+\\|(?:^|[\s""])/(?:home|Users|mnt|tmp|private|var)/|file:///)",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static void CheckDocument(byte[] data)
    {
        if (data.Length is 0 or > MaxDocument) throw new InvalidDataException(Error);
        var reader = new Utf8JsonReader(data);
        while (reader.Read())
            if (reader.TokenType is JsonTokenType.String or JsonTokenType.PropertyName &&
                LocalPath.IsMatch(reader.GetString()!)) throw new InvalidDataException(Error);
    }

    private static OutputProvenance Origin(SongClipProject project, Document document, SongClipPortablePlan? resume)
    {
        var models = new HashSet<OutputModelUse>();
        using var root = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(document));
        Collect(root.RootElement);
        if (resume is not null)
        {
            using var progress = JsonDocument.Parse(resume.Metadata);
            Collect(progress.RootElement);
        }
        var origin = new OutputProvenance
        {
            Scenario = Operation,
            CreatedUtc = project.UpdatedUtc,
            ModelScope = "shared-project",
            ModelHistory = models.Count != 0 ? "recorded" : "not-applicable",
            Models = [.. models]
        };
        _ = origin.Json();
        return origin;

        void Collect(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Array)
                foreach (var item in value.EnumerateArray()) Collect(item);
            if (value.ValueKind != JsonValueKind.Object) return;
            if (value.TryGetProperty("Id", out _) && value.TryGetProperty("Role", out _) &&
                value.TryGetProperty("Revision", out _) && value.TryGetProperty("Name", out _))
                models.Add(value.Deserialize<OutputModelUse>()!);
            else foreach (var field in value.EnumerateObject()) Collect(field.Value);
        }
    }

    private static async Task WriteDocumentAsync(ZipArchive zip, List<Part> entries, string name, byte[] bytes,
        CancellationToken token)
    {
        await using var target = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        await target.WriteAsync(bytes, token);
        entries.Add(new Part(name, bytes.Length, Digest(bytes)));
    }

    private static async Task WriteFileAsync(ZipArchive zip, List<Part> entries, FileSource source, CancellationToken token)
    {
        await using var input = File.OpenRead(source.Path);
        // ZIP's Optimal uses zlib's standard Deflate level (6). Keep it for media as well.
        await using var target = zip.CreateEntry(source.Name, CompressionLevel.Optimal).Open();
        var digest = await TransferAsync(source.Name, input, target, source.Size, token);
        if (source.ExpectedHash is not null && digest != source.ExpectedHash) throw new InvalidDataException(Error);
        entries.Add(new Part(source.Name, source.Size, digest));
    }

    private static async Task<string> TransferAsync(string name, Stream input, Stream target, long size,
        CancellationToken token)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[131072];
        var left = size;
        while (left > 0)
        {
            var length = (int)Math.Min(left, buffer.Length);
            await input.ReadExactlyAsync(buffer.AsMemory(0, length), token);
            if (left == size && !SceneName(name) && !MediaHeader(Path.GetExtension(name), buffer.AsSpan(0, length)))
                throw new InvalidDataException(Error);
            sha.AppendData(buffer, 0, length);
            await target.WriteAsync(buffer.AsMemory(0, length), token);
            left -= length;
        }
        if (await input.ReadAsync(buffer.AsMemory(0, 1), token) != 0) throw new InvalidDataException(Error);
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    // Only formats offered by the source pickers. A renamed text file must never
    // become a playlist for the media probe on the other computer.
    private static bool MediaHeader(string extension, ReadOnlySpan<byte> bytes) => extension switch
    {
        ".wav" => bytes.Length >= 12 && (bytes.StartsWith("RIFF"u8) || bytes.StartsWith("RF64"u8)) &&
            bytes[8..].StartsWith("WAVE"u8),
        ".mp3" or ".aac" => bytes.StartsWith("ID3"u8) || bytes.Length >= 2 && bytes[0] == 255 && (bytes[1] & 224) == 224,
        ".m4a" => bytes.Length >= 12 && bytes[4..].StartsWith("ftyp"u8),
        ".flac" => bytes.StartsWith("fLaC"u8) || bytes.StartsWith("ID3"u8),
        ".opus" or ".ogg" => bytes.StartsWith("OggS"u8),
        ".jpg" or ".jpeg" => bytes is [255, 216, 255, ..],
        ".png" => bytes is [137, 80, 78, 71, 13, 10, 26, 10, ..],
        ".webp" => bytes.Length >= 12 && bytes.StartsWith("RIFF"u8) && bytes[8..].StartsWith("WEBP"u8),
        _ => false
    };

    private static async Task<byte[]> ReadDocumentAsync(ZipArchiveEntry entry, int limit, string? digest,
        CancellationToken token)
    {
        if (entry.Length <= 0 || entry.Length > limit) throw new InvalidDataException(Error);
        await using var source = entry.Open();
        var bytes = new byte[(int)entry.Length];
        await source.ReadExactlyAsync(bytes, token);
        if (await source.ReadAsync(new byte[1], token) != 0 || digest is not null && Digest(bytes) != digest)
            throw new InvalidDataException(Error);
        CheckDocument(bytes);
        return bytes;
    }

    private static async Task<Dictionary<string, Part>> ReadIndexAsync(ZipArchive zip, CancellationToken token)
    {
        if (zip.Entries.Count is < 2 or > MaxScenes + MaxReferences + 4)
            throw new InvalidDataException(Error);
        var manifest = zip.GetEntry(ManifestName) ?? throw new InvalidDataException(Error);
        var data = await ReadDocumentAsync(manifest, MaxManifest, null, token);
        if (zip.Comment != Format + "/" + Version + " " + Digest(data)) throw new InvalidDataException(Error);
        var directory = JsonSerializer.Deserialize<DirectoryRecord>(data);
        if (directory is not { Format: Format, Version: Version, Origin: { Program: "LOPATA", Scenario: Operation } } ||
            directory.Entries.Length != zip.Entries.Count - 1) throw new InvalidDataException(Error);
        var result = new Dictionary<string, Part>(StringComparer.Ordinal);
        long total = 0;
        foreach (var part in directory.Entries)
        {
            if (part.Size is <= 0 or > MaxMedia || (total += part.Size) > MaxTotal || !IsHash(part.Sha256) ||
                part.Name == ManifestName || !result.TryAdd(part.Name, part) || zip.GetEntry(part.Name)?.Length != part.Size)
                throw new InvalidDataException(Error);
        }
        foreach (var entry in zip.Entries)
            if ((entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0 ||
                ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000) throw new InvalidDataException(Error);
        // Matching every distinct name and the exact count prohibits duplicate ZIP entries.
        return result;
    }
}
