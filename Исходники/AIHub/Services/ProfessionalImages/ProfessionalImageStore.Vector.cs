using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Xml;
using System.Xml.Linq;
using AIHub.Services.ImageLayers;
using AIHub.Services.VectorGraphics;
using Lopata.Updates;
using Matrix = System.Windows.Media.Matrix;

namespace AIHub.Services.ProfessionalImages;

internal sealed record ProfessionalImageVector(string Sha256, int Width, int Height, double M11 = 1, double M12 = 0,
    double M21 = 0, double M22 = 1, double X = 0, double Y = 0)
{
    internal Matrix Mapping => new(M11, M12, M21, M22, X, Y);
    internal bool IsValid => Sha256 is { Length: 64 } && Sha256.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
        Width > 0 && Height > 0 && (long)Width * Height <= LayerSource.MaxPixels &&
        new[] { M11, M12, M21, M22, X, Y }.All(value => double.IsFinite(value) && Math.Abs(value) <= 1e9) &&
        Mapping.HasInverse;

    internal ProfessionalImageVector WithMapping(Matrix matrix) => this with
    { M11 = matrix.M11, M12 = matrix.M12, M21 = matrix.M21, M22 = matrix.M22, X = matrix.OffsetX, Y = matrix.OffsetY };
}

internal sealed partial class ProfessionalImageStore
{
    private const int MaximumSvgBytes = 16 * 1024 * 1024;

    internal async Task<ProfessionalImageVersion> ImportSvgAsync(ProfessionalImageProject project, string path,
        bool asLayer, CancellationToken token, bool keepCanvas = false)
    {
        var basis = project.CurrentVersion;
        using var input = OpenRead(path);
        if (input.Length is <= 0 or > MaximumSvgBytes) throw new InvalidDataException("Vector.Error.InvalidSvg");
        var (svg, width, height) = ReadSvgViewport(input);
        var bytes = Encoding.UTF8.GetBytes(svg);
        if (bytes.Length > MaximumSvgBytes) throw new InvalidDataException("Vector.Error.InvalidSvg");
        var x = asLayer ? basis?.OriginX ?? 0 : 0;
        var y = asLayer ? basis?.OriginY ?? 0 : 0;
        var fitted = keepCanvas && asLayer && basis is not null ? FitImportedLayer(width, height, basis.Canvas) : new(0, 0, width, height);
        var vector = new ProfessionalImageVector(Convert.ToHexStringLower(SHA256.HashData(bytes)), width, height,
            M11: fitted.Width / (double)width, M22: fitted.Height / (double)height, X: x, Y: y);
        var initial = fitted.Translate(x, y);
        var canvas = asLayer && basis is not null ? basis.Canvas.Include(initial) : new ProfessionalImageCanvas(x, y, width, height);
        var name = Path.GetFileName(path);
        var raster = await RenderVectorAsync(project, vector, svg, initial, name, token);
        token.ThrowIfCancellationRequested();
        lock (project.Gate)
        {
            if (project.CurrentVersionId != basis?.Id) throw new InvalidDataException("ProfessionalImages.ProjectChanged");
            var source = VectorPath(project, vector);
            Directory.CreateDirectory(Path.GetDirectoryName(source)!);
            if (!File.Exists(source)) WriteAtomically(source, bytes, replace: false);
            CheckVectorSource(source, vector);
            var layer = new ProfessionalImageLayer(NewId(), name, WriteAsset(project, raster), x, y, Vector: vector);
            if (asLayer && basis is not null) return SaveLayerLayout(project, basis, [layer, .. LayersFor(basis)], canvas);
            var version = new ProfessionalImageVersion(NewId(), null, name, DateTimeOffset.UtcNow, layer.Asset!) { Layers = [layer] };
            Commit(project, project.Document with { CurrentVersionId = version.Id, Versions = Append(project.Versions, version) });
            return version;
        }
    }

    internal async Task<ProfessionalImageLayerPixels[]> TransformGeometryAsync(ProfessionalImageProject project,
        ProfessionalImageVersion version, IReadOnlyList<ProfessionalImageLayerPixels> sources,
        ProfessionalImageRegion initial, ProfessionalImageRegion target, double angle, CancellationToken token)
    {
        var output = new ProfessionalImageLayerPixels[sources.Count];
        var geometry = Matrix.Identity;
        geometry.Translate(-initial.X - initial.Width / 2d, -initial.Y - initial.Height / 2d);
        geometry.Scale(target.Width / (double)initial.Width, target.Height / (double)initial.Height);
        geometry.Rotate(angle);
        geometry.Translate(target.X + target.Width / 2d, target.Y + target.Height / 2d);
        var canvas = new ProfessionalImageRegion(version.OriginX, version.OriginY, version.Width, version.Height);
        for (var i = 0; i < sources.Count; i++)
        {
            token.ThrowIfCancellationRequested();
            var source = sources[i];
            if (source.Layer.Vector is not { } vector)
            {
                output[i] = ProfessionalImageTransform.TransformLayers([source], initial, target, angle, version.Width, version.Height)[0];
                continue;
            }
            var matrix = vector.Mapping;
            matrix.Translate(-version.OriginX, -version.OriginY);
            matrix.Append(geometry);
            matrix.Translate(version.OriginX, version.OriginY);
            var transformed = vector.WithMapping(matrix);
            if (!transformed.IsValid) throw new InvalidDataException("ProfessionalImages.InvalidRegion");
            var box = new System.Windows.Media.MatrixTransform(matrix).TransformBounds(new Rect(0, 0, vector.Width, vector.Height));
            box.Intersect(new Rect(canvas.X, canvas.Y, canvas.Width, canvas.Height));
            if (box.IsEmpty) throw new InvalidOperationException("ProfessionalImage.TransformOutside");
            var left = (int)Math.Floor(box.Left + 1e-8);
            var top = (int)Math.Floor(box.Top + 1e-8);
            var right = (int)Math.Ceiling(box.Right - 1e-8);
            var bottom = (int)Math.Ceiling(box.Bottom - 1e-8);
            if (right <= left || bottom <= top) throw new InvalidOperationException("ProfessionalImage.TransformOutside");
            var crop = new ProfessionalImageRegion(left, top, right - left, bottom - top);
            var svg = CheckVectorSource(VectorPath(project, vector), vector);
            var rendered = await RenderVectorAsync(project, transformed, svg, crop, source.Layer.Name, token);
            var position = crop.Translate(-version.OriginX, -version.OriginY);
            output[i] = source with
            {
                Layer = source.Layer with { Vector = transformed }, Raster = rendered, Position = position, Content = position
            };
        }
        return output;
    }

    internal static (string Svg, int Width, int Height) ReadSvgViewport(Stream input)
    {
        using var reader = XmlReader.Create(input, new XmlReaderSettings
        { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaximumSvgBytes });
        XDocument document;
        try { document = XDocument.Load(reader, LoadOptions.PreserveWhitespace); }
        catch (XmlException error) { throw new InvalidDataException("Vector.Error.InvalidSvg", error); }
        if (document.Root is not { } root) throw new InvalidDataException("Vector.Error.InvalidSvg");
        var w = Pixels(root.Attribute("width")?.Value);
        var h = Pixels(root.Attribute("height")?.Value);
        if (root.Attribute("viewBox") is null && w > 0 && h > 0)
            root.SetAttributeValue("viewBox", FormattableString.Invariant($"0 0 {w:R} {h:R}"));
        var svg = document.ToString(SaveOptions.DisableFormatting);
        var parsed = VectorSvg.Parse(svg);
        var box = parsed.Root!.Attribute("viewBox")!.Value.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        var ratio = double.Parse(box[2], CultureInfo.InvariantCulture) / double.Parse(box[3], CultureInfo.InvariantCulture);
        if (w <= 0) w = h > 0 ? h * ratio : double.Parse(box[2], CultureInfo.InvariantCulture);
        if (h <= 0) h = w / ratio;
        if (!double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0 ||
            w > LayerSource.MaxPixels || h > LayerSource.MaxPixels || Math.Ceiling(w) * Math.Ceiling(h) > LayerSource.MaxPixels)
            throw new InvalidDataException("ProfessionalImages.InvalidRegion");
        return (svg, (int)Math.Ceiling(w), (int)Math.Ceiling(h));

        static double Pixels(string? length)
        {
            if (length is null) return 0;
            length = length.Trim();
            if (length.EndsWith("px", StringComparison.OrdinalIgnoreCase)) length = length[..^2];
            return double.TryParse(length, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                double.IsFinite(value) ? value : 0;
        }
    }

    private static string VectorPath(ProfessionalImageProject project, ProfessionalImageVector vector)
    {
        if (!vector.IsValid) throw new InvalidDataException("ProfessionalImages.InvalidProject");
        var path = Path.Combine(project.RootFolder, "vectors", vector.Sha256 + ".svg");
        SafeUpdatePath.RejectLinks(path);
        return path;
    }

    private static string CheckVectorSource(string path, ProfessionalImageVector vector)
    {
        using var stream = OpenRead(path);
        if (stream.Length is <= 0 or > MaximumSvgBytes) throw new InvalidDataException("ProfessionalImages.AssetChanged");
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != vector.Sha256)
            throw new InvalidDataException("ProfessionalImages.AssetChanged");
        return Encoding.UTF8.GetString(bytes);
    }

    private static async Task<LayerSource> RenderVectorAsync(ProfessionalImageProject project, ProfessionalImageVector vector,
        string svg, ProfessionalImageRegion bounds, string name, CancellationToken token)
    {
        var root = VectorSvg.Parse(svg).Root!;
        root.SetAttributeValue("x", 0);
        root.SetAttributeValue("y", 0);
        root.SetAttributeValue("width", vector.Width);
        root.SetAttributeValue("height", vector.Height);
        var ns = root.Name.Namespace;
        var wrapper = new XElement(ns + "svg",
            new XAttribute("viewBox", FormattableString.Invariant($"{bounds.X} {bounds.Y} {bounds.Width} {bounds.Height}")),
            new XAttribute("width", bounds.Width), new XAttribute("height", bounds.Height),
            new XElement(ns + "g",
                new XAttribute("transform", FormattableString.Invariant($"matrix({vector.M11:R} {vector.M12:R} {vector.M21:R} {vector.M22:R} {vector.X:R} {vector.Y:R})")),
                root));
        var cache = Path.Combine(Path.GetDirectoryName(VectorPath(project, vector))!, Guid.NewGuid().ToString("N") + ".render.png");
        try
        {
            await VectorRenderer.RenderFrameAsync(wrapper.ToString(SaveOptions.DisableFormatting), cache, bounds.Width, bounds.Height, token);
            var raster = ProfessionalImageObjectLibrary.ReadRaster(cache);
            if (raster.Width != bounds.Width || raster.Height != bounds.Height)
                throw new InvalidDataException("Vector.Error.Render");
            return raster with { Name = name };
        }
        finally { File.Delete(cache); }
    }
}
