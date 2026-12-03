using System.IO;
using AIHub.Services;
using AIHub.Services.Books.Smart;
using AIHub.Services.ImageLayers;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class OpenCvMaintenanceTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task PrivateRasterAndOcrRuntimesRetainBothOpenCvVersions()
    {
        var stand = Environment.GetEnvironmentVariable("LOPATA_UPDATE_STAND_ROOT");
        if (Environment.GetEnvironmentVariable("LOPATA_OPENCV_MAINTENANCE_FIXTURE") != "1" || stand is null)
        {
            Assert.Inconclusive("An isolated profile and the pinned offline wheel cache are required.");
            return;
        }
        Assert.AreEqual(Path.GetFullPath(stand), AppDataPaths.BaseDirectory);
        Assert.IsNull(AppDataPaths.ProjectRoot);
        var priorConsent = ComponentLicenseGate.ConfirmAsync;
        var priorSet = EngineSetSelection.ActiveId;
        var recommended = EngineSetSelection.RecommendedId;
        ComponentLicenseGate.ConfirmAsync = (_, ct) => { ct.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(40));
        var token = timeout.Token;
        var raster = new List<string>();
        var portrait = new List<string>();
        var ocr = new List<string>();
        try
        {
            foreach (var set in new[] { "002", "003", "002" })
            {
                EngineSetSelection.Publish(set, recommended);
                var selection = new BookSmartSelection("paddle");
                var version = set == "003" ? "5.1.0.95" : "4.10.0.84";
                Assert.AreEqual(version, BookSmartRuntimeManifest.Artifacts(selection)
                    .Single(artifact => artifact.Name == "opencv-contrib-python").Version);
                Assert.IsTrue(await LayerRasterRuntime.PrepareAsync(false, null, token));
                Assert.IsTrue(await LayerRasterRuntime.PrepareAsync(false, null, token, portrait: true));
                var progress = new InlineProgress<string>(_ => { });
                var provider = new BookSmartOcrRuntime(key => key);
                var check = await provider.PrepareRuntimeAsync(selection, false, progress, token);
                if (!check.All(item => item.Ready))
                    check = await provider.PrepareRuntimeAsync(selection, true, progress, token);
                Assert.IsTrue(check.All(item => item.Ready));
                raster.Add(LayerRasterRuntime.Python);
                portrait.Add(LayerRasterRuntime.PortraitPython);
                ocr.Add(BookSmartOcrRuntime.Python(selection));
            }
            foreach (var paths in new[] { raster, portrait, ocr })
            {
                Assert.AreNotEqual(paths[0], paths[1]);
                Assert.AreEqual(paths[0], paths[2]);
                Assert.IsTrue(paths.All(File.Exists));
            }
        }
        finally
        {
            EngineSetSelection.Publish(priorSet, recommended);
            ComponentLicenseGate.ConfirmAsync = priorConsent;
        }
    }
}
