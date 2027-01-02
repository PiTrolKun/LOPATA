using System.IO;
using AIHub.Services.Character3D;

namespace AIHub.Tests;

[TestClass]
public sealed class CharacterSceneRetryTests
{
    [TestMethod]
    [DataRow("stylized","source,appearance,contour,angles")]
    [DataRow("stylized","source,contour,angles")]
    [DataRow("stylized","source,contour,portrait")]
    [DataRow("stylized","source")]
    [DataRow("hybrid","source,mask")]
    [DataRow("drawing","portrait,contour")]
    public void ReusesOnlySelectedInputsFromThisRevision(string role,string names)
    {
        var temp = Directory.CreateTempSubdirectory("scene-retry-");
        try
        {
            var store = new SceneArchive(temp.FullName);
            var prior = new SceneResult("branch","version",role,"first",DateTimeOffset.UtcNow)
            { Prompt = "Original prompt", Seed = 1802326867 };
            var selected = prior with { Asset = "chosen", Inputs = new(), Seed = 4321 };
            using var card = new SkiaSharp.SKBitmap(48, 32);
            foreach (var name in names.Split(','))
            {
                card.Erase(new SkiaSharp.SKColor((byte)(selected.Inputs.Count * 32), 0, 0));
                var jpg = name == "appearance";
                using var encoded = card.Encode(jpg ? SkiaSharp.SKEncodedImageFormat.Jpeg : SkiaSharp.SKEncodedImageFormat.Png, 93);
                selected.Inputs[name] = store.Add(encoded.ToArray(),jpg ? ".jpg" : ".png");
            }
            var results = new[]{prior,selected};
            string folder = Path.Combine(temp.FullName,"retry");
            Directory.CreateDirectory(folder);
            void Retry(string version,string action,string key) =>
                SceneRetry.CopyInputs(store,results,"branch",version,action,key,folder);
            Assert.ThrowsExactly<InvalidDataException>(()=>SceneRetry.CopyInputs(store,results,"other","version",role,"chosen",folder));
            Assert.ThrowsExactly<InvalidDataException>(()=>Retry("wrong",role,"chosen"));
            Assert.ThrowsExactly<InvalidDataException>(()=>Retry("version","render","chosen"));
            Assert.ThrowsExactly<InvalidDataException>(()=>Retry("version",role,"first"));
            Assert.AreEqual(0,Directory.GetFiles(folder).Length);
            Retry("version",role,"chosen");
            Assert.AreEqual(selected.Inputs.Count,Directory.GetFiles(folder).Length);
            foreach (var (name,asset) in selected.Inputs)
            {
                var copy = Path.Combine(folder,name+Path.GetExtension(asset));
                CollectionAssert.AreEqual(File.ReadAllBytes(store.PathFor(asset)),File.ReadAllBytes(copy));
            }
            var seed = SceneRetry.NewSeed(results, "version");
            Assert.IsFalse(results.Any(r=>r.Seed==seed));
            Assert.AreEqual("Original prompt",selected.Prompt);
        }
        finally { temp.Delete(true); }
    }
}
