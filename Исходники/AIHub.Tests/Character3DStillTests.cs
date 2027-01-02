using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.AnimatedAssets;
using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;
using AIHub.Services.ProfessionalImages;
using SkiaSharp;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class Character3DStillTests
{
    private static byte[] Frame(SKColor color)
    {
        using var bitmap = new SKBitmap(128, 128);
        bitmap.Erase(SKColors.Transparent);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint { Color = color };
        canvas.DrawRect(2, 4, 82, 100, paint);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static CardShapeOrigin Origin(byte[] png) =>
        new(CharacterProject.Key(), CharacterProject.Key(), Convert.ToHexString(SHA256.HashData(png)));

    [TestMethod]
    public void OpenEditedCopyKeepsBytesAndLeavesPinnedProjectAlone()
    {
        var root = Directory.CreateTempSubdirectory("lopata-still-");
        try
        {
            var store = new ProfessionalImageStore(root.FullName);
            var old = store.Create("Pinned", "ideogram46-realism");
            var path = Path.Combine(root.FullName, "old.png");
            File.WriteAllBytes(path, Frame(SKColors.Blue));
            store.Import(old, path);
            store.AddPin(old, new(5, 6, 40, 50), "Keep");
            var previous = File.ReadAllBytes(Path.Combine(old.Folder, "professional-image.json"));
            var png = Frame(SKColors.Red);
            var origin = Origin(png);
            Assert.ThrowsExactly<InvalidDataException>(() =>
                store.CreateShapeCopy("Mismatch", old.ModelId, Frame(SKColors.Blue), origin));
            Assert.AreEqual(old.Id, store.Current()!.Id);
            var copy = store.CreateShapeCopy("Copy", old.ModelId, png, origin);
            Assert.AreNotEqual(copy.Id, old.Id);
            var reopened = store.Open(copy.Folder, makeCurrent: false);
            var basis = reopened.CurrentVersion!;
            Assert.AreEqual(origin, basis.ShapeOrigin);
            CollectionAssert.AreEqual(png, File.ReadAllBytes(store.GetAssetPath(reopened, basis)));
            CollectionAssert.AreEqual(previous, File.ReadAllBytes(Path.Combine(old.Folder, "professional-image.json")));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public async Task AnimationDraftHasUnapprovedOriginalAndLinkAfterReload()
    {
        var root = Directory.CreateTempSubdirectory("lopata-still-animation-");
        try
        {
            var path = Path.Combine(root.FullName, "draft" + AnimationProjectStore.Extension);
            var png = Frame(SKColors.Red);
            var origin = Origin(png);
            var draft = new AnimationProject { Purpose = "decoration", Reference = png, ShapeOrigin = origin, ReferenceIsEmoji = false };
            await AnimationProjectStore.SaveAsync(path, draft);
            var reopened = await AnimationProjectStore.LoadAsync(path);
            Assert.IsFalse(reopened.ReferenceApproved);
            Assert.AreEqual(origin, reopened.ShapeOrigin);
            CollectionAssert.AreEqual(png, reopened.Reference!);
        }
        finally { root.Delete(true); }
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task SimplePoseCopiesAndVerifiesReferenceWithoutStartingAnotherTurn()
    {
        var root = Directory.CreateTempSubdirectory("lopata-still-simple-");
        var page = new ImageGenerationControl();
        try
        {
            var session = ImageGenerationSessionStore.Create(root.FullName);
            ImageGenerationSessionStore.AddTurn(new(CharacterProject.Key(), "ideogram46-realism", "Before",
                1024, 1024, [1], Path.Combine(root.FullName, "models"), session));
            var loc = new LocalizationService();
            loc.Load("ru");
            page.ConfigureOutput(new() { Folder = root.FullName }, () => { });
            page.Configure(loc.T, new StorageSettings(), 4);
            page.Restore(session);
            var png = Frame(SKColors.Red);
            var path = Path.Combine(root.FullName, "source.png");
            File.WriteAllBytes(path, png);
            var origin = Origin(png);
            Assert.IsTrue(page.CanTakeShapePose);
            await page.AddIdeogramReferencesAsync([path], origin);
            Assert.IsFalse(page.CanTakeShapePose);
            await page.AddIdeogramReferencesAsync([path], origin);
            var receipt = Directory.GetFiles(session, "source-3d.json", SearchOption.AllDirectories).Single();
            Assert.AreEqual(origin, JsonSerializer.Deserialize<CardShapeOrigin>(File.ReadAllBytes(receipt)));
            CollectionAssert.AreEqual(png, File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(receipt)!, "reference.png")));
            Assert.AreEqual("Before", ImageGenerationSessionStore.Load(session).Turns.Single().Request.Prompt);
        }
        finally { page.DisposeRuntime(); root.Delete(true); }
    }

    [TestMethod]
    public void WardrobeApprovalChecksActiveBranchRevisionRoleAndOriginalBytes()
    {
        var root = Directory.CreateTempSubdirectory("lopata-still-approval-");
        try
        {
            var store = new SceneArchive(root.FullName);
            var p = CharacterProject.Create("Set", "First", JsonSerializer.Deserialize<JsonElement>(Character3DProjectTests.Scene));
            var first = new SceneResult(p.Branch, p.Tip.Id, "drawing", store.Add(Frame(SKColors.Red), ".png"), DateTimeOffset.UtcNow);
            var older = first with { Branch = CharacterProject.Key() };
            var pose = first with { Role = "render", Asset = store.Add(Frame(SKColors.Blue), ".png") };
            p = p with { Results = [older, first, pose] };
            Assert.AreEqual(first, Character3DTransfer.WardrobeSelection(p, first.Asset, p.Tip.Id, p.Branch));
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                Character3DTransfer.WardrobeSelection(p, first.Asset, first.Revision, older.Branch));
            Assert.ThrowsExactly<InvalidOperationException>(() =>
                Character3DTransfer.WardrobeSelection(p, first.Asset, CharacterProject.Key(), p.Branch));
            Assert.ThrowsExactly<InvalidDataException>(() =>
                Character3DTransfer.WardrobeSelection(p, pose.Asset, p.Tip.Id, p.Branch));
            Assert.ThrowsExactly<InvalidDataException>(() =>
                Character3DTransfer.Prepare(store.PathFor(pose.Asset), p.Id, p.Tip.Id, first.Asset));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void OutfitFromAnotherProjectIsExplicitSecondInputAndNeverBecomesBasis()
    {
        var root = Directory.CreateTempSubdirectory("lopata-still-outfit-");
        try
        {
            using var storage = ManagedWorkStorage.Use(new(root.FullName, () => new()));
            var cards = new CardStore(Path.Combine(root.FullName, "cards"));
            var file = Path.Combine(root.FullName, "sheet.png");
            File.WriteAllBytes(file, Frame(SKColors.Blue));
            var (basis, origin) = Character3DTransfer.Prepare(file, CharacterProject.Key(), CharacterProject.Key());
            var destination = new CardProject { Name = "Shape", Age = 28, ShapeOrigin = origin };
            Character3DTransfer.Save(cards, destination, basis, "First");
            File.WriteAllBytes(file, Frame(SKColors.Green));
            var old = new CardProject { Name = "Old", Age = 22 };
            cards.Add(old, new("base", "Old base", DateTimeOffset.UtcNow), basis);
            var outfit = CardImages.Wardrobe(file, null);
            cards.Add(old, new("look", "Old coat", DateTimeOffset.UtcNow), outfit);
            var sample = Character3DTransfer.CopyOutfitSample(Character3DTransfer.CopyLook(cards, old.Id, "look"));
            var job = new CardWork(CardAction.Dress, cards.Root, destination.Id, destination.Name,
                destination.Age, destination.Beige, new CardSource?[3], LookId: destination.SelectedId, Sample: sample);
            var inputs = job.DressReferences(cards, destination);
            Assert.AreEqual(CardStyleSource.Sample, inputs.Source);
            Assert.HasCount(2, inputs.Images);
            CollectionAssert.AreEqual(basis, File.ReadAllBytes(inputs.Images[0]));
            CollectionAssert.AreEqual(outfit, File.ReadAllBytes(inputs.Images[1]));
            Assert.HasCount(1, (job with { Sample = null }).DressReferences(cards, destination).Images);
            Assert.AreEqual(origin, cards.Load(destination.Id).ShapeOrigin);
            Assert.IsNull(cards.Load(old.Id).ShapeOrigin);
            Assert.HasCount(2, cards.Load(old.Id).Looks);
            CollectionAssert.AreEqual(outfit, cards.Read(old.Id, "look"));
        }
        finally { root.Delete(true); }
    }

    [TestMethod]
    public void IllustrationPackageRejectsOtherBranchesAndRevisionsAndCorruptFrames()
    {
        var root = Directory.CreateTempSubdirectory("lopata-still-package-");
        try
        {
            var store = new SceneArchive(root.FullName);
            var project = CharacterProject.Create("Set", "First", JsonSerializer.Deserialize<JsonElement>(Character3DProjectTests.Scene));
            SceneResult Add(SKColor color) => new(project.Branch, project.Tip.Id, "render",
                store.Add(Frame(color), ".png"), DateTimeOffset.UtcNow);
            var first = Add(SKColors.Red);
            var second = Add(SKColors.Blue);
            var otherBranch = Add(SKColors.Green) with { Branch = CharacterProject.Key() };
            var otherRevision = Add(SKColors.Purple) with { Revision = CharacterProject.Key() };
            project = project with { Results = [first, second, otherBranch, otherRevision] };
            CollectionAssert.AreEqual(new[] { second, first }, ShapeIllustrations.Candidates(project, second));
            string Export(params SceneResult[] included) => ShapeIllustrations.WritePackage(root.FullName, store,
                project, second, included.Select(r => r.Asset).ToHashSet(), CancellationToken.None);
            Assert.ThrowsExactly<InvalidDataException>(() => Export(second, otherBranch));
            Assert.ThrowsExactly<InvalidDataException>(() => Export(second, otherRevision));
            Assert.ThrowsExactly<InvalidDataException>(() => Export(first));
            var folder = Export(first, second);
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, "source-3d.json")));
            Assert.AreEqual(project.Tip.Id, manifest.RootElement.GetProperty("revision").GetString());
            var files = manifest.RootElement.GetProperty("files");
            Assert.AreEqual(2, files.GetArrayLength());
            CollectionAssert.AreEqual(File.ReadAllBytes(store.PathFor(second.Asset)),
                File.ReadAllBytes(Path.Combine(folder, files[0].GetProperty("file").GetString()!)));
            File.WriteAllBytes(store.PathFor(first.Asset), Frame(SKColors.Purple));
            Assert.ThrowsExactly<InvalidDataException>(() => Export(first, second));
            Assert.IsEmpty(Directory.GetDirectories(root.FullName, "*.part"));
        }
        finally { root.Delete(true); }
    }
}
