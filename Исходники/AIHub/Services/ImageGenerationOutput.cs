using System.IO;
using System.Text.Json;
using AIHub.Models;
using SkiaSharp;

namespace AIHub.Services;

/// <summary>Derived delivery file; the canonical model PNG remains the recovery checkpoint.</summary>
public static class ImageGenerationOutput
{
    public static string PathFor(ImageGenerationRequest request, int index) =>
        request.OutputLongestSide == 0 && request.OutputFormat == ImageGenerationFileFormat.Png
        ? ImageGenerationSessionStore.ResultPath(request, index)
        : Path.Combine(request.SessionDirectory, request.Id + "_" + index + ".output-" + request.OutputLongestSide + Extension(request.OutputFormat));

    internal static string FormatId(ImageGenerationFileFormat format) => format switch
    {
        ImageGenerationFileFormat.Png => "png",
        ImageGenerationFileFormat.Jpeg => "jpeg",
        ImageGenerationFileFormat.WebP => "webp",
        _ => throw new ArgumentException("Generation.InvalidInput", nameof(format))
    };

    internal static string Extension(ImageGenerationFileFormat format) => format == ImageGenerationFileFormat.Jpeg
        ? ".jpg" : "." + FormatId(format);

    public static bool IsReady(ImageGenerationRequest request, int index)
    {
        var size = ImageOutputDimensions.Fit(request.Width, request.Height, request.OutputLongestSide);
        var path = PathFor(request, index);
        if (request.OutputFormat == ImageGenerationFileFormat.Png)
            return ImageGenerationRuntime.IsValidImage(path, request with { Width = size.Width, Height = size.Height });
        if (!File.Exists(path)) return false;
        using var codec = SKCodec.Create(path);
        var encoding = request.OutputFormat == ImageGenerationFileFormat.Jpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Webp;
        return codec is not null && codec.EncodedFormat == encoding && codec.Info.Width == size.Width && codec.Info.Height == size.Height;
    }

    public static ImageGenerationResult Prepare(ImageGenerationRequest request, ImageGenerationResult result, CancellationToken token) =>
        Prepare(request, result, token, ImageGenerationTiming.Default);

    internal static ImageGenerationResult Prepare(ImageGenerationRequest request, ImageGenerationResult result, CancellationToken token,
        ImageGenerationTiming timing)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if (!ImageOutputDimensions.IsSupported(request.OutputLongestSide)) throw new ArgumentException("Generation.InvalidOutputSize");
            var source = ImageGenerationSessionStore.ResultPath(request, result.Index);
            if (!ImageGenerationRuntime.IsValidImage(source, request)) throw new InvalidDataException("Generation.InvalidImage");
            var ready = IsReady(request, result.Index);
            var stamp = !result.Exported && ImageGenerationTiming.CanStamp(request);
            if (!ready || stamp)
            {
                var size = ImageOutputDimensions.Fit(request.Width, request.Height, request.OutputLongestSide);
                var algorithm = ImageRasterScaler.Algorithm(request.Width, request.Height, size.Width, size.Height);
                var original = PngTextMetadata.Read(source);
                if (stamp && !original.ContainsKey("LOPATA"))
                    original = ImageGenerationMetadata.Create(request, result.Index, DateTimeOffset.UtcNow, result.Runtime);
                IReadOnlyDictionary<string, string> Fields(double? seconds) =>
                    ImageGenerationMetadata.ForOutput(original, request, size.Width, size.Height, algorithm, seconds);
                if (!ready)
                {
                    ImageRasterScaler.Save(source, PathFor(request, result.Index), size.Width, size.Height, request.OutputFormat,
                        Fields(null), token, stamp ? () => Fields(GenerationHistory.MeasurePublication(ImageGenerationCatalog.BackgroundKind)) : null);
                    if (!IsReady(request, result.Index)) throw new InvalidDataException("Generation.InvalidImage");
                }
                else timing.StampExisting(request, seconds => Fields(seconds), size.Width, size.Height, token);
            }
            token.ThrowIfCancellationRequested();
            return ImageGenerationSessionStore.UpdateResult(request, result.Index, current => current with { ProcessingError = null });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or System.Xml.XmlException)
        {
            return ImageGenerationSessionStore.UpdateResult(request, result.Index, current => current with
            { ProcessingError = error.Message, Exported = false });
        }
    }
}
