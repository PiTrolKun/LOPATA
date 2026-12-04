using System.Globalization;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.VectorGraphics;
using Lopata.Updates;

namespace AIHub.Services.Collages;

internal static class CollageFiles
{
    internal static async Task<CollageImage> OpenAsync(string path, ImageUtilityProcessor decoder, CancellationToken token)
    {
        path = Path.GetFullPath(path);
        LayerSource source;
        if (Path.GetExtension(path).Equals(".svg", StringComparison.OrdinalIgnoreCase))
        {
            using var input = File.OpenRead(path);
            var (svg, width, height) = ProfessionalImageStore.ReadSvgViewport(input);
            var scratch = Path.Combine(ManagedWorkStorage.Current.ScratchRoot("Collages"), Guid.NewGuid().ToString("N") + ".png");
            try
            {
                await VectorRenderer.RenderFrameAsync(svg, scratch, width, height, token).ConfigureAwait(false);
                source = await ProfessionalImageImport.ReadAsync(scratch, decoder, token).ConfigureAwait(false);
            }
            finally { File.Delete(scratch); }
        }
        else source = await ProfessionalImageImport.ReadAsync(path, decoder, token).ConfigureAwait(false);

        var pixels = BitmapSource.Create(source.Width, source.Height, 96, 96, PixelFormats.Bgra32, null, source.Pixels, source.Width * 4);
        pixels.Freeze();
        return new(path, pixels);
    }

    internal static async Task WriteAsync(BitmapSource pixels, string destination, OutputProvenance facts,
        ImageUtilityProcessor processor, CancellationToken token)
    {
        destination = Path.GetFullPath(destination);
        SafeUpdatePath.RejectLinks(destination);
        var format = ImageUtilityFormats.Get(Path.GetExtension(destination).TrimStart('.'));
        if (format.Id is not ("png" or "jpeg" or "webp")) throw new InvalidDataException("ImageUtility.Error.Format");
        var directory = format.Id == "png" ? Path.GetDirectoryName(destination)! : ManagedWorkStorage.Current.ScratchRoot("Collages");
        Directory.CreateDirectory(directory);
        var staging = Path.Combine(directory, ".lopata-collage-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            await Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(pixels));
                using var output = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                encoder.Save(output);
            }, token).ConfigureAwait(false);

            if (format.Id == "png")
            {
                PngMetadataWriter.Write(staging, new Dictionary<string, string>
                {
                    ["Software"] = facts.Program,
                    ["LOPATA_PRODUCER"] = facts.Program + " " + facts.ProgramVersion,
                    ["Creation Time"] = (facts.CreatedUtc ?? facts.ExportedUtc).ToString("O", CultureInfo.InvariantCulture),
                    ["LOPATA"] = facts.Json(),
                    ["XML:com.adobe.xmp"] = facts.Xmp()
                }, token);
                token.ThrowIfCancellationRequested();
                File.Move(staging, destination, overwrite: true);
            }
            else await processor.ExportComposedImageAsync(staging, destination, format, facts, token).ConfigureAwait(false);
        }
        finally { File.Delete(staging); }
    }
}
