using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageObjectLibraryTests
{
    [STATestMethod]
    public void NamedObjectReopensWithExactCutoutAndExportsProvenance()
    {
        var stand = Directory.CreateTempSubdirectory("lopata-pro-object-tests-");
        try
        {
            var libraryPath = Path.Combine(stand.FullName, "objects");
            var library = new ProfessionalImageObjectLibrary(libraryPath);
            var bitmap = MakeImage();
            const int width = 5;
            var mask = LayerMask.Build(width * width, bits =>
            {
                bits[1 * width + 1] = true;
                bits[2 * width + 3] = true;
                bits[3 * width + 1] = true;
            });
            var projectId = Guid.NewGuid().ToString("N");
            var versionId = Guid.NewGuid().ToString("N");
            var source = new ProfessionalImageProvenance("edit", "qwen-test", "local", stand.FullName)
            {
                ModelRevision = "r42", EngineSet = "002", EngineRevision = "backend-r7",
                Parameters = new Dictionary<string, string> { ["path"] = stand.FullName }
            };
            var item = library.Save("Плащ", bitmap, mask, projectId, versionId, segmentationId: "sam2", segmentationRevision: "revision",
                sourceProvenance: source);
            var duplicate = library.Save("Второе имя", bitmap, mask, projectId, versionId,
                sourceProvenance: source with { ModelRevision = stand.FullName });
            Assert.AreNotEqual(item.Id, duplicate.Id);
            Assert.AreEqual(library.GetPath(item.Id), library.GetPath(duplicate.Id));

            var reopened = new ProfessionalImageObjectLibrary(libraryPath);
            var entries = reopened.List();
            Assert.HasCount(2, entries);
            var restored = entries.Single(saved => saved.Id == item.Id);
            Assert.AreEqual("Плащ", restored.Name);
            Assert.AreEqual(projectId, restored.Origin.SourceProjectId);
            Assert.AreEqual(versionId, restored.Origin.SourceVersionId);
            Assert.AreEqual(mask.Key, restored.Origin.SourceMaskHash);
            Assert.AreEqual("r42", restored.Origin.ModelRevision);
            Assert.IsNull(entries.Single(saved => saved.Id == duplicate.Id).Origin.ModelRevision);
            Assert.AreEqual(new ProfessionalImageRegion(1, 1, 3, 3), restored.Origin.SourceRegion);
            var cutout = reopened.GetImage(item.Id);
            var pixels = ReadPixels(cutout);
            CollectionAssert.AreEqual(new byte[] { 21, 51, 80, 129 }, pixels[..4]);
            CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 0 }, pixels[4..8]);
            CollectionAssert.AreEqual(new byte[] { 23, 52, 80, 0 }, pixels[20..24]);
            CollectionAssert.AreEqual(new byte[] { 21, 53, 80, 131 }, pixels[24..28]);

            var exported = Path.Combine(stand.FullName, "shared.png");
            reopened.Export(item.Id, exported, "Автор");
            CollectionAssert.AreEqual(pixels, ProfessionalImageObjectLibrary.ReadRaster(exported).Pixels);
            var metadata = PngTextMetadata.Read(exported);
            Assert.AreEqual("LOPATA", metadata["Software"]);
            Assert.AreEqual("Автор", metadata["Author"]);
            using var provenance = JsonDocument.Parse(metadata["LOPATA"]);
            var origin = provenance.RootElement.GetProperty("Origin");
            Assert.AreEqual("sam2", origin.GetProperty("SegmentationId").GetString());
            Assert.AreEqual("revision", origin.GetProperty("SegmentationRevision").GetString());
            Assert.AreEqual(versionId, origin.GetProperty("SourceVersionId").GetString());
            Assert.AreEqual("qwen-test", origin.GetProperty("ModelId").GetString());
            Assert.AreEqual("r42", origin.GetProperty("ModelRevision").GetString());
            Assert.AreEqual("002", origin.GetProperty("EngineSet").GetString());
            Assert.AreEqual("backend-r7", origin.GetProperty("EngineRevision").GetString());
            Assert.IsFalse(metadata["LOPATA"].Contains(stand.Name, StringComparison.Ordinal));
            Assert.ThrowsExactly<IOException>(() => reopened.Export(item.Id, reopened.GetPath(item.Id)));

            File.WriteAllBytes(reopened.GetPath(item.Id), [100, 200]);
            Assert.ThrowsExactly<InvalidDataException>(() => reopened.GetPath(item.Id));
            Assert.ThrowsExactly<InvalidDataException>(() => reopened.GetImage(item.Id));
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void OnePixelObjectRemainsUsableAfterCopyIntoAnotherProject()
    {
        var stand = Directory.CreateTempSubdirectory("lopata-pro-tiny-object-tests-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var target = store.Create("Получатель", "main");
            var library = new ProfessionalImageObjectLibrary(Path.Combine(stand.FullName, "objects"));
            var mask = LayerMask.Area(5, 5, new(2, 2, 1, 1));
            var sourceId = Guid.NewGuid().ToString("N");
            var item = library.Save("Точка", MakeImage(), mask, sourceId, versionId: null, candidateId: Guid.NewGuid().ToString("N"));
            Assert.AreEqual(1, item.Width);
            Assert.AreEqual(1, item.Height);
            var image = library.GetPath(item.Id);
            var reference = store.AddReference(target, image, "reusable-object", objectOrigin: item.Origin, name: item.Name);
            File.Delete(image);

            var reopened = store.Open(target.Folder);
            var restored = reopened.References.Single();
            Assert.AreEqual(reference.Id, restored.Id);
            Assert.AreEqual(item.Name, restored.Name);
            Assert.AreEqual(sourceId, restored.ObjectOrigin!.SourceProjectId);
            Assert.AreEqual(item.Origin.SourceCandidateId, restored.ObjectOrigin.SourceCandidateId);
            CollectionAssert.AreEqual(new byte[] { 22, 52, 80, 130 }, ReadPixels(store.GetBitmap(reopened, restored)));
        }
        finally { stand.Delete(recursive: true); }
    }

    private static BitmapSource MakeImage()
    {
        const int width = 5;
        var pixels = new byte[width * width * 4];
        for (var y = 0; y < width; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var index = (y * width + x) * 4;
                pixels[index] = (byte)(20 + x);
                pixels[index + 1] = (byte)(50 + y);
                pixels[index + 2] = 80;
                pixels[index + 3] = (x, y) == (3, 2) ? (byte)0 : (byte)(128 + y);
            }
        }
        return BitmapSource.Create(width, width, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
    }

    private static byte[] ReadPixels(BitmapSource bitmap)
    {
        var stride = bitmap.PixelWidth * 4;
        var pixels = new byte[stride * bitmap.PixelHeight];
        bitmap.CopyPixels(pixels, stride, 0);
        return pixels;
    }
}
