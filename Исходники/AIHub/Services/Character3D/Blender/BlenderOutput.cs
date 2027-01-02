using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using Lopata.Updates;
using SkiaSharp;

namespace AIHub.Services.Character3D;

internal static class BlenderOutput
{
    private static void VerifyReceipt(JsonElement receipt, BlenderFrame frame, string? id)
    {
        var job = receipt.GetProperty("jobId").GetString();
        if (!Guid.TryParseExact(job, "N", out _) || (id != null && id != job) ||
            receipt.GetProperty("sceneSha256").GetString() != frame.Digest ||
            receipt.GetProperty("version").GetString() != "4.5.18 LTS" ||
            receipt.GetProperty("engine").GetString() != "CYCLES" ||
            receipt.GetProperty("device").GetString() != "CPU" ||
            receipt.GetProperty("samples").GetInt32() != frame.Samples ||
            receipt.GetProperty("width").GetInt32() != frame.Width ||
            receipt.GetProperty("height").GetInt32() != frame.Height ||
            receipt.GetProperty("transparent").GetBoolean() != frame.Transparent)
            throw Invalid();
    }

    private static string PixelDigest(string path, BlenderFrame frame)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png ||
            codec.Info.Width != frame.Width || codec.Info.Height != frame.Height ||
            (frame.Transparent && codec.Info.AlphaType == SKAlphaType.Opaque))
            throw Invalid();
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        using var pixels = new SKBitmap(info);
        if (codec.GetPixels(info, pixels.GetPixels()) != SKCodecResult.Success) throw Invalid();
        return Convert.ToHexStringLower(SHA256.HashData(pixels.GetPixelSpan()));
    }

    internal static void VerifyExisting(string path, BlenderFrame frame)
    {
        SafeUpdatePath.RejectLinks(path);
        if (!File.Exists(path) || new FileInfo(path).Length is < 64 or > 96 * 1024 * 1024) throw Invalid();
        var fields = PngTextMetadata.Read(path);
        if (!fields.TryGetValue("LOPATA", out var provenance) ||
            !fields.TryGetValue("LOPATA_RENDER", out var proof) ||
            !fields.TryGetValue("LOPATA_PIXELS_BGRA_SHA256", out var expected)) throw Invalid();
        using var facts = JsonDocument.Parse(provenance);
        using var receipt = JsonDocument.Parse(proof);
        if (facts.RootElement.GetProperty("Program").GetString() != "LOPATA" ||
            facts.RootElement.GetProperty("Scenario").GetString() != "character_3d/blender") throw Invalid();
        VerifyReceipt(receipt.RootElement, frame, null);
        if (PixelDigest(path, frame) != expected) throw Invalid();
    }

    internal static async Task PublishAsync(BlenderFrame frame, string folder, string id, string path,
        DateTimeOffset started, TimeSpan duration, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var raw = Path.Combine(folder, "frame.png");
        var proof = Path.Combine(folder, "proof.json");
        SafeUpdatePath.RejectLinks(raw);
        SafeUpdatePath.RejectLinks(proof);
        if (!File.Exists(raw) || new FileInfo(raw).Length is < 64 or > 96 * 1024 * 1024 ||
            !File.Exists(proof) || new FileInfo(proof).Length is < 128 or > 128 * 1024)
            throw Invalid();
        using var doc = JsonDocument.Parse(await File.ReadAllBytesAsync(proof, token));
        var receipt = doc.RootElement;
        VerifyReceipt(receipt, frame, id);

        var facts = new OutputProvenance
        {
            CreatedUtc = started, Scenario = "character_3d/blender",
            GenerationSeconds = duration.TotalSeconds
        };
        var metadata = new Dictionary<string, string>
        {
            ["Software"] = facts.Program,
            ["LOPATA_PRODUCER"] = facts.Program + " " + facts.ProgramVersion,
            ["Creation Time"] = started.ToString("O", CultureInfo.InvariantCulture),
            ["LOPATA"] = facts.Json(),
            ["XML:com.adobe.xmp"] = facts.Xmp(),
            ["LOPATA_RENDER"] = receipt.GetRawText()
        };

        // Stage beside the final path, including when output and workspace reside on different drives.
        var parent = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(parent);
        SafeUpdatePath.RejectLinks(path);
        var stage = Path.Combine(parent, "." + id + ".partial.png");
        try
        {
            await using (var source = File.OpenRead(raw))
            await using (var copy = new FileStream(stage, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                await source.CopyToAsync(copy, token);
                copy.Flush(true);
                copy.Position = 0;
                var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(copy, token));
                if (hash != receipt.GetProperty("rawPngSha256").GetString()) throw Invalid();
            }
            metadata["LOPATA_PIXELS_BGRA_SHA256"] = PixelDigest(stage, frame);
            PngMetadataWriter.Write(stage, metadata, token);
            var fields = PngTextMetadata.Read(stage);
            if (metadata.Any(kv => !fields.TryGetValue(kv.Key, out var value) || kv.Value != value)) throw Invalid();
            if (PixelDigest(stage, frame) != metadata["LOPATA_PIXELS_BGRA_SHA256"]) throw Invalid();
            token.ThrowIfCancellationRequested();
            File.Move(stage, path, overwrite: false);
        }
        finally
        {
            if (File.Exists(stage)) File.Delete(stage);
        }
    }

    private static InvalidDataException Invalid() => new("Character3D.BlenderOutput");
}
