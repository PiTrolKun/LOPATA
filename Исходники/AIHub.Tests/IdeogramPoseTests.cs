using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.CharacterCards;
using AIHub.Services.VisualScenario;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass]
public sealed class IdeogramPoseTests
{
    private static ImageGenerationRequest Request(string[] paths) =>
        new(Guid.NewGuid().ToString("N"), IdeogramSession.ModelId, "Study", 1024, 1024, [42], "", "")
        { ReferenceImages = paths, PoseReferences = true };

    [TestMethod]
    public void PoseModeRequiresThreeInputsAndRealism()
    {
        Assert.AreEqual(2, VisualComponents.ImageLimit(VisualComponents.Realism));
        foreach (var count in new[] { 0, 1, 2, 4 })
        {
            var invalid = Request(Enumerable.Repeat("x.png", count).ToArray());
            Assert.AreEqual("Generation.InvalidInput",
                Assert.ThrowsExactly<ArgumentException>(() => ImageGenerationCatalog.Validate(invalid)).Message);
            Assert.ThrowsExactly<ArgumentException>(() => IdeogramSession.DrawPayload(invalid, 0, "test.png"));
        }
        var other = Request(["1.png", "2.png", "3.png"]) with { ModelId = VisualComponents.Base };
        Assert.ThrowsExactly<ArgumentException>(() => ImageGenerationCatalog.Validate(other));
        Assert.ThrowsExactly<ArgumentException>(() => IdeogramSession.DrawPayload(other, 0, "test.png"));
    }

    [TestMethod]
    public void DrawOrderAndOptInBelongToOneRequestOnly()
    {
        var source = Request(["contour.png", "body.png", "portrait.png"]);
        var ordinary = source with { PoseReferences = false };
        JsonElement Payload(ImageGenerationRequest request) =>
            JsonSerializer.SerializeToElement(IdeogramSession.DrawPayload(request, 0, "test.png"));
        var first = Payload(source);
        Assert.IsTrue(first.GetProperty("poseReferences").GetBoolean());
        CollectionAssert.AreEqual(source.ReferenceImages, first.GetProperty("references").Deserialize<string[]>());
        Assert.ThrowsExactly<ArgumentException>(() => Payload(ordinary));
        Assert.AreEqual("Generation.Ideogram.ReferenceLimit",
            Assert.ThrowsExactly<ArgumentException>(() => ImageGenerationCatalog.Validate(ordinary)).Message);
        var next = Payload(ordinary with { ReferenceImages = source.ReferenceImages[..2] });
        Assert.IsFalse(next.GetProperty("poseReferences").GetBoolean());
        Assert.AreEqual(2, next.GetProperty("references").GetArrayLength());

        var saved = JsonSerializer.SerializeToNode(source)!.AsObject();
        Assert.IsFalse(saved.ContainsKey("PoseReferences"));
        saved["PoseReferences"] = true;
        var restored = saved.Deserialize<ImageGenerationRequest>()!;
        Assert.IsFalse(restored.PoseReferences);
        Assert.ThrowsExactly<ArgumentException>(() => ImageGenerationCatalog.Validate(restored));
        Assert.IsTrue(CardEngine.SameDraw(restored, source));
        var reversed = source with { ReferenceImages = source.ReferenceImages.Reverse().ToArray() };
        Assert.IsFalse(CardEngine.SameDraw(restored, reversed));
    }

    [TestMethod]
    public void ReopeningSessionKeepsPathsButDoesNotAuthorizeAnOrdinaryDraw()
    {
        var temp = Directory.CreateTempSubdirectory("ideogram-reopen-");
        try
        {
            var request = Request(["contour.png", "body.png", "portrait.png"]) with { SessionDirectory = temp.FullName };
            ImageGenerationSessionStore.EnsureInitialized(temp.FullName, request.Id);
            ImageGenerationSessionStore.AddTurn(request);
            var previous = ImageGenerationSessionStore.Load(temp.FullName).Turns.Single().Request;
            Assert.IsFalse(previous.PoseReferences);
            Assert.IsTrue(CardEngine.SameDraw(previous, request));
            Assert.ThrowsExactly<ArgumentException>(() => ImageGenerationCatalog.Validate(previous));
        }
        finally { temp.Delete(true); }
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(260)]
    [DataRow(308)]
    public void ThirdSourceMustExistAndDecode(int requestedLength)
    {
        var temp = Directory.CreateTempSubdirectory("ideogram-3d-");
        try
        {
            var folder = Path.Combine(temp.FullName, "Кадр из 3D");
            const string last = "3.png";
            if (requestedLength > 0)
            {
                var extra = requestedLength - Path.Combine(folder, last).Length;
                while (extra > 1)
                {
                    var step = Math.Min(extra, 80);
                    if (extra == step + 1) step--;
                    folder = Path.Combine(folder, new string('x', step - 1));
                    extra -= step;
                }
            }
            Directory.CreateDirectory(folder);
            var paths = new[] { "1.png", "2.png", last }.Select(n => Path.Combine(folder, n)).ToArray();
            if (requestedLength > 0 && paths[2].Length < requestedLength) Assert.Fail("Test path is too short.");
            using var bitmap = new SKBitmap(32, 32);
            bitmap.Erase(SKColors.White);
            using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
            var image = data.ToArray();
            File.WriteAllBytes(paths[0], image);
            File.WriteAllBytes(paths[1], image);
            var request = Request(paths);
            ImageGenerationCatalog.Validate(request with { PoseReferences = false, ReferenceImages = paths[..2] });
            Assert.ThrowsExactly<FileNotFoundException>(() => ImageGenerationCatalog.Validate(request));
            using var small = new SKBitmap(8, 8);
            using var tiny = small.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(paths[2], tiny.ToArray());
            Assert.AreEqual("Generation.Ideogram.ReferenceSize",
                Assert.ThrowsExactly<InvalidDataException>(() => ImageGenerationCatalog.Validate(request)).Message);
            File.WriteAllBytes(paths[2], image);
            ImageGenerationCatalog.Validate(request);
        }
        finally { temp.Delete(true); }
    }
}
