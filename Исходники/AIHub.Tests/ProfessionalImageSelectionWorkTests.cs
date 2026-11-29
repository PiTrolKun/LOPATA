using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Services;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ProfessionalImageSelectionWorkTests
{
    [STATestMethod]
    public async Task ClickProposalSurvivesReopeningAndRetryWithoutRunningTheWorkerAgain()
    {
        var folder = Directory.CreateTempSubdirectory("LOPATA-ProClick-");
        var controller = ApplicationBackgroundOperations.Current;
        try
        {
            ApplicationBackgroundOperations.Current = null;
            var store = new ProfessionalImageStore(Path.Combine(folder.FullName, "projects"));
            var project = store.Create("Click", ProfessionalImageExecutor.Profiles[0]);
            var pixels = Enumerable.Repeat(0xFF229955u, 16).ToArray();
            pixels[5] = 0;
            var frame = BitmapSource.Create(4, 4, 96, 96, PixelFormats.Bgra32, null, pixels, 16);
            var file = Path.Combine(folder.FullName, "base.png");
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using (var output = File.Create(file)) encoder.Save(output);
            var version = store.Import(project, file);
            var expected = LayerMask.Build(pixels.Length, bits => { bits[0] = bits[1] = bits[4] = true; });
            var broader = LayerMask.Build(pixels.Length, bits => { bits[0] = bits[1] = bits[4] = bits[5] = true; });
            var wrongObject = LayerMask.Build(pixels.Length, bits => bits[15] = true);
            var calls = 0;
            var work = new ProfessionalObjectWork(store, (source, x, y, _) =>
            {
                calls++;
                Assert.AreEqual((0, 0), (x, y));
                Assert.AreEqual((4, 4), (source.Width, source.Height));
                return Task.FromResult(new[] { broader, expected, wrongObject });
            });
            var state = work.Capture(project, frame, null, 0, 0, "Select");
            var first = await work.RunAsync(state, default);
            Assert.HasCount(1, first.Options);
            Assert.AreEqual(version.Id, first.Input.BaseVersionId);
            Assert.AreEqual(expected.Key, store.ReadMask(store.Open(project.RootFolder), first.Options[0], 4, 4).Key);
            Assert.AreEqual(first.Options[0], work.OpenResult(project.RootFolder, state.Id)!.Options[0]);
            var repeated = await work.RunAsync(state, default);
            Assert.AreEqual(first.Options[0], repeated.Options[0]);
            Assert.AreEqual(1, calls);
        }
        finally
        {
            ApplicationBackgroundOperations.Current = controller;
            folder.Delete(recursive: true);
        }
    }
}
