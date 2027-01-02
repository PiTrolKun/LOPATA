using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using SkiaSharp;

namespace AIHub.Services.CharacterCards;

internal static class CardImages
{
    internal const int Width = 1920;
    internal const int Height = 1080;
    private static readonly SKColor Background = new(144, 144, 144);
    private static readonly SKSamplingOptions Sampling = new(SKCubicResampler.Mitchell);

    internal static byte[] Assemble(IReadOnlyList<string> threePaths, string? author, bool generated,
        OutputModelUse? advisor = null)
    {
        if (threePaths.Count != 3 || threePaths.Any(string.IsNullOrWhiteSpace)) throw Invalid();
        return Render(threePaths, "character-cards/base", author, generated, advisor);
    }

    internal static byte[] Wardrobe(string path, string? author, OutputModelUse? advisor = null) =>
        Render([path], "character-cards/wardrobe", author, true, advisor);

    // Fit each view separately so portrait or square sheets keep their three column centres.
    internal static byte[] ShapeSheet(byte[] sheet, OutputProvenance? original)
    {
        var source = Decode(sheet);
        if (source.Width < 3) throw Invalid();
        using var card = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(card);
        canvas.Clear(Background);
        using var bitmap = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        Marshal.Copy(source.Pixels, 0, bitmap.GetPixels(), source.Pixels.Length);
        using var image = SKImage.FromBitmap(bitmap);
        var scale = Math.Min((float)Width / source.Width, (float)Height / source.Height);
        for (var i = 0; i < 3; i++)
        {
            var left = i * source.Width / 3;
            var right = (i + 1) * source.Width / 3;
            var from = new SKRect(left, 0, right, source.Height);
            var w = Math.Min(Width / 3f, from.Width * scale);
            var h = source.Height * scale;
            var to = SKRect.Create((i + .5f) * Width / 3 - w / 2, (Height - h) / 2, w, h);
            canvas.DrawImage(image, from, to, Sampling);
        }
        canvas.Flush();
        return Encode(card, new OutputProvenance
        {
            Scenario = "character-cards/base", CreatedUtc = DateTimeOffset.UtcNow,
            ModelHistory = original is null ? "original-source-history-unknown" : "recorded-3d-sheet",
            Models = original?.Models ?? []
        });
    }

    internal static BitmapSource Preview(string path, int width = 0) => Preview(Read(path), width);

    internal static BitmapSource Preview(byte[] png, int width = 0)
    {
        var source = Decode(png);
        if (width > 0 && width < source.Width)
        {
            var height = Math.Max(1, (int)Math.Round(width * (double)source.Height / source.Width));
            using var thumb = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(thumb);
            canvas.Clear(SKColors.Transparent);
            Draw(canvas, source, new(0, 0, width, height));
            canvas.Flush();
            return Frozen(width, height, PixelFormats.Pbgra32, thumb.Bytes);
        }
        return Frozen(source.Width, source.Height, PixelFormats.Bgra32, source.Pixels);
    }

    private static BitmapSource Frozen(int width, int height, System.Windows.Media.PixelFormat format, byte[] pixels)
    {
        var result = BitmapSource.Create(width, height, 96, 96, format, null, pixels, width * 4);
        result.Freeze();
        return result;
    }

    private static byte[] Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length is <= 0 or > LayerSource.MaxInputBytes) throw Invalid();
        var bytes = new byte[(int)file.Length];
        file.ReadExactly(bytes);
        return bytes;
    }

    private static LayerSource Decode(byte[] bytes)
    {
        // Use the same decoded orientation for stored columns and screen previews, including EXIF.
        try { return LayerSource.Load("card", bytes); }
        catch (InvalidDataException e) { throw new InvalidDataException("Cards.ImageInvalid", e); }
    }

    private static void Draw(SKCanvas canvas, LayerSource source, SKRect target)
    {
        using var bitmap = new SKBitmap(source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul);
        Marshal.Copy(source.Pixels, 0, bitmap.GetPixels(), source.Pixels.Length);
        using var image = SKImage.FromBitmap(bitmap);
        canvas.DrawImage(image, target, Sampling);
    }

    private static byte[] Render(IReadOnlyList<string> paths, string scenario, string? author,
        bool generated, OutputModelUse? advisor)
    {
        using var card = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(card);
        canvas.Clear(Background);
        var column = Width / paths.Count;
        for (var i = 0; i < paths.Count; i++)
        {
            var source = Decode(Read(paths[i]));
            var scale = Math.Min((double)column / source.Width, (double)Height / source.Height);
            var width = Math.Max(1, (int)Math.Round(source.Width * scale));
            var height = Math.Max(1, (int)Math.Round(source.Height * scale));
            var left = i * column + (column - width) / 2;
            var top = (Height - height) / 2;
            Draw(canvas, source, new(left, top, left + width, top + height));
        }
        canvas.Flush();
        return Encode(card, Provenance(scenario, paths, author, generated, advisor));
    }

    private static byte[] Encode(SKBitmap card, OutputProvenance facts)
    {
        using var encoded = card.Encode(SKEncodedImageFormat.Png, 100) ?? throw Invalid();
        var temp = Path.GetTempFileName();
        try
        {
            using (var stream = File.OpenWrite(temp)) encoded.SaveTo(stream);
            OutputImageMetadata.Write(temp, "png", Width, Height, facts);
            return File.ReadAllBytes(temp);
        }
        finally { File.Delete(temp); }
    }

    private static OutputProvenance Provenance(string scenario, IReadOnlyList<string> paths,
        string? author, bool generated, OutputModelUse? advisor)
    {
        var models = new HashSet<OutputModelUse>();
        if (generated)
        {
            // Generated PNGs carry a runtime receipt. Never infer the revision from current settings.
            var artist = ImageGenerationCatalog.Get(IdeogramSession.ModelId);
            foreach (var path in paths)
            {
                if (!Path.GetExtension(path).Equals(".png", StringComparison.OrdinalIgnoreCase)) continue;
                try
                {
                    if (!PngTextMetadata.Read(path).TryGetValue("LOPATA", out var text)) continue;
                    using var json = JsonDocument.Parse(text);
                    var root = json.RootElement;
                    if (root.ValueKind == JsonValueKind.Object
                        && root.TryGetProperty("ModelId", out var id) && id.ValueKind == JsonValueKind.String
                        && id.GetString() == artist.Id && root.TryGetProperty("ModelRevision", out var revision)
                        && revision.ValueKind == JsonValueKind.String && revision.GetString() is { Length: > 0 and <= 128 } value
                        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
                        models.Add(new(artist.Id, artist.Name, value, "image generation"));
                }
                // Imported columns need not contain generation metadata.
                catch (Exception e) when (e is InvalidDataException or JsonException or EndOfStreamException) { }
            }
            if (models.Count == 0) models.Add(new(artist.Id, artist.Name, "", "image generation; revision unknown"));
        }
        if (advisor is not null) models.Add(advisor);
        return new()
        {
            Scenario = scenario, CreatedUtc = DateTimeOffset.UtcNow, Author = author,
            ModelHistory = "current-operation-recorded; original-source-history-unknown", Models = models.ToArray()
        };
    }

    internal static OutputProvenance Validate(string staged, byte[] png)
    {
        // Keep arbitrary Unicode and long Windows project paths out of native file APIs.
        using var data = SKData.CreateCopy(png);
        using var codec = SKCodec.Create(data);
        if (codec is null || codec.EncodedFormat != SKEncodedImageFormat.Png || codec.FrameCount > 1
            || codec.Info.Width != Width || codec.Info.Height != Height) throw Invalid();
        using var bitmap = new SKBitmap(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) != SKCodecResult.Success) throw Invalid();
        var fields = PngTextMetadata.Read(staged);
        if (!fields.TryGetValue("LOPATA", out var json)
            || JsonSerializer.Deserialize<OutputProvenance>(json) is not
                { Program: "LOPATA", Scenario: "character-cards/base" or "character-cards/wardrobe",
                    CreatedUtc: not null, Models: not null } facts) throw Invalid();
        _ = facts.Json();
        return facts;
    }

    private static InvalidDataException Invalid() => new("Cards.ImageInvalid");
}
