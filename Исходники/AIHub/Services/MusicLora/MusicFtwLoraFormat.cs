using System.Buffers.Binary;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace AIHub.Services.MusicLora;

internal static partial class MusicFtwLoraFormat
{
    internal const string BaseRevision = "532edc584eb7d3f127980003462b28f07efb4791";
    private const int MaxHeader = 1024 * 1024;
    private const int MaxRank = 512; // Ruach 2.1.2 Trainer's published sound-rank range.
    internal const long MaxFileBytes = 8 + MaxHeader + 38L * 32768 * MaxRank * 4;

    [GeneratedRegex(@"\Adiffusion_model\.model\.layers\.(0|[1-9][0-9]?)\.(mlp\.(?:down_proj|gate_up_proj)|self_attn\.(?:o_proj|qkv_proj))\.lora_([AB])\.weight\z",
        RegexOptions.CultureInvariant)]
    private static partial Regex TensorName();

    internal static async Task CopyAsync(Stream source, Stream destination, bool generated, DateTimeOffset created,
        CancellationToken token)
    {
        if (source.Length is <= 8 or > MaxFileBytes) throw Invalid();
        byte[] prefix = new byte[8];
        await source.ReadExactlyAsync(prefix, token);
        var length = BinaryPrimitives.ReadInt64LittleEndian(prefix);
        if (length is <= 0 or > MaxHeader || length > source.Length - prefix.Length) throw Invalid();
        var header = new byte[(int)length];
        await source.ReadExactlyAsync(header, token);
        try
        {
            using var document = JsonDocument.Parse(header);
            Validate(document.RootElement, source.Length - source.Position, generated);
            if (generated)
            {
                var stamped = JsonNode.Parse(header)!.AsObject();
                var metadata = new JsonObject
                {
                    ["base_revision"] = BaseRevision,
                    ["lopata_product"] = "LOPATA",
                    ["lopata_version"] = ApplicationBuildVersion.Value,
                    ["lopata_operation"] = "music.lora.train",
                    ["lopata_created_at"] = created.ToString("O"),
                    ["lopata_base_model"] = MusicFtwCatalog.Family
                };
                if (stamped["__metadata__"]?["completed_steps"]?.GetValue<string>() is { } count &&
                    int.TryParse(count, out var steps) && steps > 0) metadata["completed_steps"] = count;
                stamped["__metadata__"] = metadata;
                var encoded = JsonSerializer.SerializeToUtf8Bytes(stamped);
                var paddedLength = (encoded.Length + 7) & ~7;
                header = new byte[paddedLength];
                header.AsSpan().Fill((byte)' ');
                encoded.CopyTo(header, 0);
                BinaryPrimitives.WriteInt64LittleEndian(prefix, header.Length);
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException or
            OverflowException or KeyNotFoundException || ex is InvalidDataException { Message: "Music.Lora.Search.TensorMismatch" })
        {
            throw Invalid(ex);
        }
        await destination.WriteAsync(prefix, token);
        await destination.WriteAsync(header, token);
        await source.CopyToAsync(destination, token);
    }

    private static void Validate(JsonElement root, long dataLength, bool generated)
    {
        if (root.ValueKind != JsonValueKind.Object) throw Invalid();
        MusicLoraTensorRules.ValidateStorage(root, dataLength);
        var tensors = new Dictionary<(int Layer, string Module, bool B), (int Rank, string DType)>();
        var metadataSeen = false;
        var pinned = false;
        foreach (var member in root.EnumerateObject())
        {
            if (member.Name == "__metadata__")
            {
                if (metadataSeen || member.Value.ValueKind != JsonValueKind.Object) throw Invalid();
                metadataSeen = true;
                var names = new HashSet<string>();
                foreach (var field in member.Value.EnumerateObject())
                {
                    if (!names.Add(field.Name) || field.Value.ValueKind != JsonValueKind.String) throw Invalid();
                    if (field.Name != "base_revision") continue;
                    if (field.Value.GetString() != BaseRevision) throw Invalid();
                    pinned = true;
                }
                continue;
            }

            var key = TensorName().Match(member.Name);
            if (!key.Success || !int.TryParse(key.Groups[1].Value, out var layer) || layer >= 38 ||
                member.Value.ValueKind != JsonValueKind.Object) throw Invalid();
            var module = key.Groups[2].Value;
            var b = key.Groups[3].Value == "B";
            var (input, output) = module switch
            {
                "mlp.down_proj" => (6144, 2048),
                "mlp.gate_up_proj" => (2048, 12288),
                "self_attn.o_proj" => (2048, 2048),
                _ => (2048, 4096)
            };
            var dtype = member.Value.GetProperty("dtype").GetString()!;
            var shape = member.Value.GetProperty("shape");
            if (member.Value.EnumerateObject().DistinctBy(property => property.Name).Count() != 3 ||
                member.Value.EnumerateObject().Count() != 3 ||
                shape.GetArrayLength() != 2)
                throw Invalid();
            var rank = shape[b ? 1 : 0].GetInt32();
            var features = shape[b ? 0 : 1].GetInt32();
            if (rank is < 1 or > MaxRank || features != (b ? output : input) ||
                !tensors.TryAdd((layer, module, b), (rank, dtype))) throw Invalid();
        }
        if (tensors.Count == 0 || (generated && !pinned) ||
            (!pinned && !tensors.Keys.Any(key => key.Layer >= 28))) throw Invalid();
        foreach (var ((layer, module, b), tensor) in tensors)
            if (tensors.GetValueOrDefault((layer, module, !b)) != tensor) throw Invalid();
    }

    internal static InvalidDataException Invalid(Exception? inner = null) =>
        new("Music.Lora.Local.InvalidFormat", inner);
}
