using System.Diagnostics;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageImportFormatsTests
{
    [TestMethod]
    [DataRow("tiff")]
    [DataRow("psd")]
    [DataRow("avif")]
    [DataRow("gif")]
    public async Task BundledDecoderFeedsBothEditorImportPaths(string format)
    {
        var executable = Environment.GetEnvironmentVariable("LOPATA_TEST_IMAGE_RUNTIME");
        if (executable is null || !File.Exists(executable)) Assert.Inconclusive("The bundled ImageMagick path is required.");
        using var root = new TestFolder();
        var path = Path.Combine(root.Directory, "source." + format);
        var start = new ProcessStartInfo(executable!) { UseShellExecute = false, CreateNoWindow = true };
        foreach (var argument in new[] { "-size", "16x18", "xc:none", "-fill", "#e24b39", "-draw", "rectangle 5,4 11,12", path })
            start.ArgumentList.Add(argument);
        using (var process = Process.Start(start)!)
        {
            await process.WaitForExitAsync();
            Assert.AreEqual(0, process.ExitCode);
        }
        var decoder = new ImageUtilityProcessor(executable);
        StringAssert.Contains(await ProfessionalImageImport.FilterAsync("Images", decoder, CancellationToken.None), "*." + format);
        var source = await ProfessionalImageImport.ReadAsync(path, decoder, CancellationToken.None);
        Assert.AreEqual(16, source.Width);
        Assert.AreEqual(18, source.Height);
        Assert.AreEqual((byte)0, source.Pixels[3]);
        var store = new ProfessionalImageStore(root.Directory);
        var project = store.Create("Import test", "qwen-turbo");
        var basis = store.Import(project, source);
        var stacked = store.ImportLayer(project, source);
        Assert.AreEqual(1, ProfessionalImageStore.LayersFor(basis).Count);
        Assert.AreEqual(2, ProfessionalImageStore.LayersFor(stacked).Count);
    }

    private sealed class TestFolder : IDisposable
    {
        public string Directory { get; } = Path.Combine(Path.GetTempPath(), "lopata-image-import-" + Guid.NewGuid().ToString("N"));
        public TestFolder() => System.IO.Directory.CreateDirectory(Directory);
        public void Dispose() => System.IO.Directory.Delete(Directory, true);
    }
}
