using System.Windows.Media.Imaging;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageProjectTests
{
    [STATestMethod]
    public void PartialAcceptanceKeepsProtectedAndUntouchedPixelsAcrossBranchesAndReopen()
    {
        using var stand = new ImageStand();
        var project = stand.Store.Create("Обложка", "main");
        var originalPath = stand.Raster("original.png", 5, 4, (x, y) => [(byte)(40 + x), (byte)(70 + y), 90, 120]);
        var original = stand.Store.Import(project, originalPath);
        var pin = stand.Store.AddPin(project, new(2, 1, 1, 1), "Заголовок");
        var oldPixels = Pixels(stand.Store.GetBitmap(project, original));
        File.Delete(originalPath);
        CollectionAssert.AreEqual(new byte[] { 42, 71, 90, 120 }, Pixel(oldPixels, 5, 2, 1));
        var mainEdit = new ProfessionalImageProvenance("edit", "actual-a", "provider-a", "Плащ") { Seed = 42 };
        var alternateEdit = new ProfessionalImageProvenance("edit", "actual-b", "provider-b", "Воротник")
        {
            Parameters = new Dictionary<string, string> { ["resolution"] = "3×3" }
        };
        var first = stand.Store.AddCandidate(project, original, stand.Raster("coat.png", 5, 4, (x, y) =>
            (x, y) == (2, 0) ? Pixel(oldPixels, 5, x, y) : [5, 8, 13, 0]), mainEdit);
        var second = stand.Store.AddCandidate(project, original, stand.Raster("collar.png", 3, 3, (_, _) => [24, 29, 33, 127]),
            alternateEdit, new(2, 0, 3, 3));
        Assert.AreEqual(original.Id, project.CurrentVersionId);

        var firstVersion = stand.Store.Accept(project, first, new(0, 0, 4, 3));
        var keepEarlier = stand.Store.PreviewAcceptance(project, second, preferCandidate: false);
        var takeNewer = stand.Store.PreviewAcceptance(project, second);
        Assert.AreEqual(5, keepEarlier.OverlapPixels);
        Assert.AreEqual(1, keepEarlier.ProtectedPixels);
        Assert.AreEqual(3, keepEarlier.ChangedPixels);
        Assert.AreEqual(8, takeNewer.ChangedPixels);
        CollectionAssert.AreEqual(Pixel(oldPixels, 5, 2, 0), Pixel(Pixels(keepEarlier.Bitmap), 5, 2, 0));
        CollectionAssert.AreEqual(new byte[] { 5, 8, 13, 0 }, Pixel(Pixels(keepEarlier.Bitmap), 5, 3, 1));
        CollectionAssert.AreEqual(new byte[] { 24, 29, 33, 127 }, Pixel(Pixels(takeNewer.Bitmap), 5, 3, 1));

        var keepVersion = stand.Store.Accept(project, second, preferCandidate: false);
        Assert.AreEqual(firstVersion.Id, stand.Store.Undo(project)?.Id);
        var takeVersion = stand.Store.Accept(project, second);
        var reopened = stand.Store.Open(project.Folder);
        Assert.AreEqual(takeVersion.Id, reopened.CurrentVersionId);
        Assert.AreEqual(pin.Id, reopened.Pins.Single().Id);
        Assert.AreEqual(2, reopened.Candidates.Count);
        Assert.AreEqual(4, reopened.Versions.Count);
        var history = stand.Store.GetLineage(reopened, takeVersion);
        CollectionAssert.AreEqual(new[] { original.Id, firstVersion.Id, takeVersion.Id }, history.Select(item => item.Id).ToArray());
        Assert.AreEqual("actual-a", history[1].Provenance?.ModelId);
        Assert.AreEqual(42L, history[1].Provenance?.Seed);
        Assert.AreEqual("3×3", history[2].Provenance?.Parameters["resolution"]);
        Assert.AreEqual(second.Id, history[2].CandidateId);
        Assert.AreEqual(second.AllowedRegion, history[2].AppliedRegion);
        Assert.AreEqual(pin.Region, history[2].ProtectedRegions.Single());
        var committed = Pixels(stand.Store.GetBitmap(reopened, takeVersion));
        CollectionAssert.AreEqual(Pixels(takeNewer.Bitmap), committed);
        CollectionAssert.AreEqual(Pixel(oldPixels, 5, 2, 1), Pixel(committed, 5, 2, 1));
        CollectionAssert.AreEqual(Pixel(oldPixels, 5, 3, 3), Pixel(committed, 5, 3, 3));
        CollectionAssert.AreEqual(new byte[] { 5, 8, 13, 0 }, Pixel(committed, 5, 0, 0));
        Assert.AreEqual(keepVersion.Id, stand.Store.SetCurrentVersion(reopened, keepVersion.Id).Id);
        CollectionAssert.AreEqual(Pixels(keepEarlier.Bitmap), Pixels(stand.Store.GetBitmap(reopened, keepVersion)));
    }

    [STATestMethod]
    public void RetriedAttachmentKeepsStoredCandidateAndCanBeAcceptedAfterReopening()
    {
        using var stand = new ImageStand();
        var project = stand.Store.Create("Новый холст", "primary");
        var jobId = Guid.NewGuid().ToString("N");
        var result = stand.Raster("result.png", 2, 2, (_, _) => [7, 17, 23, 255]);
        var execution = new ProfessionalImageProvenance("generate", "effective", "provider", "Новый холст");
        var candidate = stand.Store.AddCandidate(project, null, result, execution, candidateId: jobId);
        File.Delete(result);
        var reopened = stand.Store.Current()!;
        Assert.AreEqual(candidate.Id, stand.Store.AddCandidate(reopened, null, result, execution, candidateId: jobId).Id);
        Assert.AreEqual(1, reopened.Candidates.Count);
        Assert.IsNull(reopened.CurrentVersion);
        var generated = stand.Store.Accept(reopened, candidate);
        Assert.AreEqual(generated.Id, stand.Store.Current()?.CurrentVersionId);
        Assert.AreEqual("effective", generated.Provenance?.ModelId);
    }

    [STATestMethod]
    public void ExportKeepsPixelBytesAndWritesActualLineageWithoutLeakingInputPaths()
    {
        using var stand = new ImageStand();
        var project = stand.Store.Create("Экспорт", "planned-model");
        var input = stand.Raster("my-local-input.png", 3, 3, (_, _) => [12, 34, 56, 0]);
        var source = stand.Store.Import(project, input);
        var modelOutput = stand.Raster("model-output.png", 3, 3, (_, _) => [43, 21, 64, 172]);
        var provenance = new ProfessionalImageProvenance("edit", "actual-model", "actual-provider", input)
        {
            EngineSet = "002",
            ModelRevision = "r42",
            References = [input],
            Parameters = new Dictionary<string, string> { ["inputPath"] = input }
        };
        var candidate = stand.Store.AddCandidate(project, source, modelOutput, provenance);
        var version = stand.Store.Accept(project, candidate, new(1, 1, 1, 1));
        var reopened = stand.Store.Open(project.Folder);
        var destination = stand.PathFor("export.png");

        ProfessionalImageExport.Write(stand.Store, reopened, version, destination, "Тестовый автор");

        var exported = LayerSource.Load(destination, File.ReadAllBytes(destination));
        CollectionAssert.AreEqual(Pixels(stand.Store.GetBitmap(reopened, version)), exported.Pixels);
        var metadata = PngTextMetadata.Read(destination);
        Assert.AreEqual("LOPATA", metadata["Software"]);
        Assert.AreEqual("Тестовый автор", metadata["Author"]);
        using var document = JsonDocument.Parse(metadata["LOPATA"]);
        var lineage = document.RootElement.GetProperty("Lineage");
        Assert.AreEqual(2, lineage.GetArrayLength());
        Assert.AreEqual(candidate.Id, lineage[1].GetProperty("CandidateId").GetString());
        Assert.AreEqual("actual-model", lineage[1].GetProperty("Model").GetProperty("ModelId").GetString());
        Assert.AreEqual("r42", lineage[1].GetProperty("Model").GetProperty("ModelRevision").GetString());
        Assert.IsFalse(metadata["LOPATA"].Contains("my-local-input.png", StringComparison.Ordinal));
        Assert.IsFalse(metadata["LOPATA"].Contains("model-output.png", StringComparison.Ordinal));
        Assert.IsFalse(metadata["LOPATA"].Contains("inputPath", StringComparison.Ordinal));
    }

    [STATestMethod]
    public async Task SvgLayerRetainsItsSourceAndRerendersFromItAfterReopening()
    {
        using var stand = new ImageStand();
        var store = stand.Store;
        var project = store.Create("SVG", "main");
        var basis = store.EnsureTextCanvas(project, 64, 48, "Canvas");
        var input = stand.PathFor("emblem.svg");
        await File.WriteAllTextAsync(input, """
            <svg xmlns="http://www.w3.org/2000/svg" width="24" height="20">
              <path d="M2 2H22V18H2Z" fill="#e32105"/>
              <path d="M5 4L18 16" stroke="#fff" stroke-width=".7"/>
            </svg>
            """);
        var original = await store.ImportSvgAsync(project, input, asLayer: true, CancellationToken.None);
        Assert.AreEqual(basis.Id, original.ParentId);
        var id = ProfessionalImageStore.LayersFor(original)[0].Id;
        var svg = ProfessionalImageStore.LayersFor(original)[0].Vector;
        Assert.IsNotNull(svg);
        Assert.AreEqual("emblem.svg", ProfessionalImageStore.LayersFor(original)[0].Name);
        File.Delete(input);
        var reopened = store.Open(project.RootFolder, makeCurrent: false);
        Assert.AreEqual(svg, ProfessionalImageStore.LayersFor(reopened.CurrentVersion!)[0].Vector);
        var originalPixels = Pixels(store.GetBitmap(reopened, original));
        Assert.AreEqual((byte)0, Pixel(originalPixels, 64, 0, 0)[3]);

        var before = ReadVector(reopened, original);
        var large = before.Position;
        var small = large with { Width = large.Width / 2, Height = large.Height / 2 };
        var reduced = await Edit(reopened, original, before, large, small);
        var stored = store.Open(project.RootFolder, makeCurrent: false);
        var again = ReadVector(stored, stored.CurrentVersion!);
        Assert.AreEqual(svg.Sha256, again.Layer.Vector?.Sha256);
        Assert.AreEqual(.5, again.Layer.Vector!.M11, .00001);
        var restored = await Edit(stored, reduced, again, small, large);

        Assert.AreEqual(svg, ProfessionalImageStore.LayersFor(restored)[0].Vector);
        CollectionAssert.AreEqual(originalPixels, Pixels(store.GetBitmap(stored, restored)));
        var destination = stand.PathFor("composition.png");
        ProfessionalImageExport.Write(store, stored, restored, destination, null);
        CollectionAssert.AreEqual(originalPixels, LayerSource.Load(destination, File.ReadAllBytes(destination)).Pixels);

        ProfessionalImageLayerPixels ReadVector(ProfessionalImageProject owner, ProfessionalImageVersion revision) =>
            ProfessionalImageLayerMovement.Trim(store.ReadMoveLayers(owner, revision).Selected(id)!);

        async Task<ProfessionalImageVersion> Edit(ProfessionalImageProject owner, ProfessionalImageVersion version,
            ProfessionalImageLayerPixels source, ProfessionalImageRegion from, ProfessionalImageRegion to)
        {
            var transformed = await store.TransformGeometryAsync(owner, version, [source], from, to, 0, CancellationToken.None);
            return store.CommitLayerTransforms(owner, version, [source], transformed);
        }
    }

    [STATestMethod]
    public async Task EditorExportsThroughTheStandardRasterEncodersWithExactRequestedNames()
    {
        using var stand = new ImageStand();
        var store = stand.Store;
        var project = store.Create("Export formats", "main");
        var basis = store.Import(project, stand.Raster("input.png", 32, 24, (x, y) =>
            x < 10 ? [0, 0, 0, 0] : [(byte)(x * 3), (byte)(y * 6), 180, 255]));
        var processor = new ImageUtilityProcessor();
        Assert.IsTrue(processor.IsAvailable);
        var offered = await processor.GetFormatsAsync();
        foreach (var extension in new[] { "jpg", "webp", "tiff", "bmp", "gif", "avif" })
        {
            Assert.IsTrue(offered.Any(format => format.Id == ImageUtilityFormats.Get(extension).Id), extension);
            var destination = stand.PathFor("Export test " + extension + "." + extension);
            await ProfessionalImageExport.WriteAsync(store, project, basis, destination, "Author", processor, CancellationToken.None);
            Assert.IsTrue(File.Exists(destination), extension);
            var info = await processor.InspectAsync(destination);
            Assert.AreEqual((32, 24), (info.Width, info.Height), extension);
            if (extension == "webp")
                Assert.AreEqual((byte)0, LayerSource.Load(destination, File.ReadAllBytes(destination)).Pixels[3]);
        }
    }

    [STATestMethod]
    public void ExpansionAcceptsFragmentsAndKeepsExactPinsAcrossReopenAndUndo()
    {
        using var stand = new ImageStand();
        var store = stand.Store;
        var project = store.Create("Холст", "main");
        var original = store.Import(project, stand.Raster("original.png", 4, 3,
            (x, y) => [(byte)(40 + x), (byte)(70 + y), 90, 120]));
        var originalPixels = Pixels(store.GetBitmap(project, original));
        var exactPin = store.SaveMask(project, 4, 3, LayerMask.Build(12, bits =>
        {
            bits[0] = true;
            bits[5] = true;
        }));
        store.AddPin(project, exactPin);
        project.Appearance = new(original.Id, exactPin, "Деталь");
        store.Save(project);
        var region = new ProfessionalImageRegion(-2, -1, 4, 3);
        var expansion = ProfessionalImageExpansion.FromSelection(original.Width, original.Height, region)!;
        Assert.AreEqual(new ProfessionalImageExpansion(6, 4, 2, 1), expansion);
        var provenance = new ProfessionalImageProvenance("edit", "artist", "local", "Дорисовать");
        var older = store.AddCandidate(project, original, stand.Raster("old-grid.png", 4, 3,
            (_, _) => [10, 20, 30, 255]), provenance, new(0, 0, 3, 2));
        var candidate = store.AddCandidate(project, original, stand.Raster("expanded.png", 6, 4,
            (_, _) => [11, 21, 31, 255]), provenance, expansion.Place(region), expansion: expansion);

        var partial = store.Accept(project, candidate, new(1, 0, 2, 1));
        Assert.AreEqual((5, 4, -1, -1), (partial.Width, partial.Height, partial.OriginX, partial.OriginY));
        var partialPixels = Pixels(store.GetBitmap(project, partial));
        CollectionAssert.AreEqual(Pixel(originalPixels, 4, 0, 0), Pixel(partialPixels, 5, 1, 1));
        CollectionAssert.AreEqual(new byte[] { 11, 21, 31, 255 }, Pixel(partialPixels, 5, 0, 0));

        var preview = store.PreviewAcceptance(project, candidate);
        Assert.AreEqual((6, 4, 2), (preview.Bitmap.PixelWidth, preview.Bitmap.PixelHeight, preview.ProtectedPixels));
        Assert.AreEqual((2, 1), (store.CandidatePins(project, candidate).Single().Region.X,
            store.CandidatePins(project, candidate).Single().Region.Y));
        var expanded = store.Accept(project, candidate);
        project = store.Open(project.Folder);
        Assert.AreEqual(expansion, project.Candidates.Single(item => item.Id == candidate.Id).Expansion);
        var acceptedPixels = Pixels(store.GetBitmap(project, expanded));
        CollectionAssert.AreEqual(Pixels(preview.Bitmap), acceptedPixels);
        CollectionAssert.AreEqual(Pixel(originalPixels, 4, 0, 0), Pixel(acceptedPixels, 6, 2, 1));
        CollectionAssert.AreEqual(Pixel(originalPixels, 4, 1, 1), Pixel(acceptedPixels, 6, 3, 2));
        CollectionAssert.AreEqual(Pixel(originalPixels, 4, 3, 0), Pixel(acceptedPixels, 6, 5, 1));
        CollectionAssert.AreEqual(new byte[] { 11, 21, 31, 255 }, Pixel(acceptedPixels, 6, 3, 1));
        CollectionAssert.AreEqual(new byte[4], Pixel(acceptedPixels, 6, 5, 0));
        Assert.AreEqual(new ProfessionalImageRegion(2, 1, 3, 2), store.CandidateEditRegion(project, older));
        Assert.AreEqual(2, store.PreviewAcceptance(project, older, preferCandidate: false).OverlapPixels);
        Assert.AreEqual(store.ActivePins(project, expanded).Single().Region,
            store.AppearanceRegion(project, project.Appearance!, expanded));
        Assert.AreEqual(partial.Id, store.Undo(project)?.Id);
        Assert.AreEqual(original.Id, store.Undo(project)?.Id);
        Assert.AreEqual(exactPin, store.ActivePins(project, original).Single().Region);
    }

    [STATestMethod]
    public void ExpansionAllowsASeparatedWorkAreaAndLeavesTheGapTransparent()
    {
        using var stand = new ImageStand();
        var store = stand.Store;
        var project = store.Create("Холст", "main");
        var original = store.Import(project, stand.Raster("original.png", 4, 3, (_, _) => [10, 20, 30, 200]));
        var selection = new ProfessionalImageRegion(1, 5, 2, 2);
        var expansion = ProfessionalImageExpansion.FromSelection(original.Width, original.Height, selection)!;
        Assert.AreEqual(new ProfessionalImageExpansion(4, 7, 0, 0), expansion);
        Assert.IsNull(ProfessionalImageExpansion.FromSelection(4, 3, new(0, 1, 2, 1)));
        Assert.ThrowsExactly<InvalidDataException>(() => ProfessionalImageExpansion.FromSelection(4, 3,
            new(int.MinValue, 1, 2, 1)));
        var modelInput = store.CreateExpansionInput(project, original, expansion);
        var inputPixels = LayerSource.Load(modelInput, File.ReadAllBytes(modelInput)).Pixels;
        CollectionAssert.AreEqual(new byte[] { 128, 128, 128, 255 }, Pixel(inputPixels, 4, 0, 3));
        CollectionAssert.AreEqual(new byte[] { 10, 20, 30, 200 }, Pixel(inputPixels, 4, 0, 2));
        var basePreview = store.ExpansionBaseBitmap(project, original, expansion);
        CollectionAssert.AreEqual(new byte[4], Pixel(Pixels(basePreview), 4, 0, 3));
        var candidate = store.AddCandidate(project, original, stand.Raster("expanded.png", 4, 7, (_, _) => [5, 9, 17, 255]),
            new("edit", "artist", "local", "Дорисовать"), selection, expansion: expansion);
        var accepted = store.Accept(project, candidate);
        Assert.AreEqual((4, 7, 4), (accepted.Width, accepted.Height, accepted.ChangedPixels));
        var pixels = Pixels(store.GetBitmap(project, accepted));
        CollectionAssert.AreEqual(new byte[] { 10, 20, 30, 200 }, Pixel(pixels, 4, 1, 2));
        CollectionAssert.AreEqual(new byte[4], Pixel(pixels, 4, 1, 3));
        CollectionAssert.AreEqual(new byte[4], Pixel(pixels, 4, 0, 5));
        CollectionAssert.AreEqual(new byte[] { 5, 9, 17, 255 }, Pixel(pixels, 4, 1, 5));
    }

    private static byte[] Pixels(BitmapSource bitmap)
    {
        var pixels = new byte[bitmap.PixelWidth * bitmap.PixelHeight * 4];
        bitmap.CopyPixels(pixels, bitmap.PixelWidth * 4, 0);
        return pixels;
    }

    private static byte[] Pixel(byte[] raster, int width, int x, int y) => raster.AsSpan((y * width + x) * 4, 4).ToArray();

    private sealed class ImageStand : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("lopata-pro-image-tests-");
        internal ProfessionalImageStore Store => new(Path.Combine(_folder.FullName, "projects"));
        internal string PathFor(string name) => Path.Combine(_folder.FullName, name);

        internal string Raster(string name, int width, int height, Func<int, int, byte[]> pixel)
        {
            var path = PathFor(name);
            var pixels = new byte[width * height * 4];
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    pixel(x, y).CopyTo(pixels, (y * width + x) * 4);
            var raster = new LayerSource(name, [], width, height, pixels);
            File.WriteAllBytes(path, raster.Encode(raster.Frame, forModel: false));
            return path;
        }

        public void Dispose() => _folder.Delete(recursive: true);
    }
}
