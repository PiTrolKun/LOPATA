using System.IO;
using System.Text.Json;
using AIHub.Services.Character3D;
using AIHub.Services;
using AIHub.Services.CharacterCards;
using AIHub.Services.VisualScenario;

namespace AIHub.Tests;

[TestClass]
public sealed class CharacterFrameArtistTests
{
    [TestMethod]
    public void SketchIsFirstAndOriginalStaysAvailableForMaskAndLegacyCheckpoints()
    {
        var temp = Directory.CreateTempSubdirectory("frame-input-");
        try
        {
            string[] Names(bool masked) => CardEngine.FrameReferences(temp.FullName,masked)
                .Select(p=>Path.GetFileName(p)!).ToArray();
            CollectionAssert.AreEqual(new[]{"source.png"},Names(false));
            File.WriteAllBytes(Path.Combine(temp.FullName,"contour.png"),[]);
            CollectionAssert.AreEqual(new[]{"contour.png"},Names(false));
            File.WriteAllBytes(Path.Combine(temp.FullName,"portrait.png"),[]);
            CollectionAssert.AreEqual(new[]{"contour.png","portrait.png"},Names(false));
            CollectionAssert.AreEqual(new[]{"source.png"},Names(true));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    public void SketchIsFirstWhenAloneAndAppearanceIsAnExactRevisionAsset()
    {
        var temp = Directory.CreateTempSubdirectory("pose-original-");
        try
        {
            var folder = temp.FullName;
            var archive = new SceneArchive(folder);
            using var card = new SkiaSharp.SKBitmap(48, 32);
            card.Erase(SkiaSharp.SKColors.MediumTurquoise);
            using var encoded = card.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 93);
            var original = encoded.ToArray();
            var asset = archive.Add(original, ".jpg");
            var scene = JsonSerializer.SerializeToElement(new { refs = new[] { new { asset } } });
            Assert.ThrowsExactly<InvalidDataException>(() =>
                CardEngine.CopyAppearance(archive,scene,new string('0',64)+".jpg",folder));
            File.WriteAllBytes(Path.Combine(folder,"contour.png"),[]);
            string[] Names(bool masked=false) => CardEngine.FrameReferences(folder,masked)
                .Select(p=>Path.GetFileName(p)!).ToArray();
            File.WriteAllBytes(Path.Combine(folder,"angles.png"),[]);
            CollectionAssert.AreEqual(new[]{"contour.png","angles.png"},Names());
            CardEngine.CopyAppearance(archive,scene,asset,folder);
            CollectionAssert.AreEqual(original,File.ReadAllBytes(Path.Combine(folder,"appearance.jpg")));
            CollectionAssert.AreEqual(new[]{"appearance.jpg","contour.png","angles.png"},Names());
            CollectionAssert.AreEqual(new[]{"source.png"},Names(true));
            File.Delete(Path.Combine(folder,"angles.png"));
            CollectionAssert.AreEqual(new[]{"appearance.jpg","contour.png"},Names());
        }
        finally { temp.Delete(true); }
    }

    [TestMethod, DoNotParallelize]
    public async Task ArtistOnPreparedFrameOptIn()
    {
        var folder = Environment.GetEnvironmentVariable("LOPATA_3D_TEST_ARTIST_FOLDER");
        if (string.IsNullOrEmpty(folder)) Assert.Inconclusive("Optional local reference and Realism Engine required");
        Assert.IsTrue(Path.IsPathFullyQualified(folder) && File.Exists(Path.Combine(folder, "contour.png")));
        Assert.IsFalse(Directory.Exists(Path.Combine(folder, "session")));
        await EngineSetService.Shared.InitializeForRunAsync();
        var engine = new CardEngine(new VisualComponents(new StorageSettingsStore().LoadOrCreate(),1)) { Standalone = true };
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        try
        {
            var progress = new Progress<int>(x => Console.WriteLine($"Realism {x}%"));
            var output = await engine.DrawFrameAsync(folder,1802326867,false,progress,limit.Token);
            Assert.IsTrue(new FileInfo(output).Length > 1000);
            Assert.IsFalse(File.ReadAllBytes(output).SequenceEqual(File.ReadAllBytes(Path.Combine(folder,"source.png"))));
            Console.WriteLine(output);
        }
        finally { await engine.RetireAsync(); }
    }
}
