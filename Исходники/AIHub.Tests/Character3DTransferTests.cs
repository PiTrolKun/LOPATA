using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Controls.ProfessionalImages;
using AIHub.Services;
using AIHub.Services.Character3D;
using AIHub.Services.CharacterCards;
using AIHub.Services.Characters;
using AIHub.Services.ExternalAgents;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.Shorts;
using AIHub.Services.SongClip;
using AIHub.Services.VisualScenario;
using AIHub.Services.VoiceNotifications;
using SkiaSharp;
using static AIHub.Services.ScenarioNavigationCatalog;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class Character3DTransferTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task ClipShapeCreatesSeparateStagingDraft(bool light) => ScenarioNavigationTests.Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("lopata-3d-clip-");
        try
        {
            var store = new SongClipStore(root.FullName);
            var loc = new LocalizationService();
            loc.Load("ru");
            var view = new SongClipControl(loc.T, store);
            var old = SongClipProject.CreateDraft();
            old.Name = "Original";
            old.Settings.Prompt = "Original prompt";
            store.Save(old);
            view.OpenProject(old.Id);
            var png = Sheet();
            var origin = new CardShapeOrigin(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Convert.ToHexString(SHA256.HashData(png)));
            Assert.IsTrue(view.AcceptShape(png, "3D · Лист", origin, light));
            Assert.AreEqual("Original prompt", store.Load(old.Id).Settings.Prompt);
            var draft = store.List().Single(x => x.Name == "3D · Лист");
            var entry = SongClipReferences.For(draft).Single();
            SongClipDirectionReference.Validate(entry);
            Assert.AreEqual("staging", entry.Direction!.Category);
            Assert.AreEqual("none", entry.Direction.Role);
            Assert.IsFalse(entry.Direction.CanSing);
            Assert.AreEqual("", draft.PendingAttemptId);
            Assert.AreEqual(light, SongClipControl.CanOpenLightDraft(draft));
            Assert.AreEqual("", draft.Song);
            Assert.IsEmpty(draft.Results);
            CollectionAssert.AreEqual(png, File.ReadAllBytes(store.Resolve(draft.Id, entry.File)));
            if (light)
            {
                var card = draft.LightPro!.Materials.Cards.Single();
                Assert.AreEqual("composition", card.Category);
                Assert.AreEqual(entry.Direction.EntityId, card.Id);
                Assert.AreEqual(entry.File, card.Files.Single());
                Assert.IsFalse(view.AcceptShape(png, "Duplicate", origin, false));
            }
        }
        finally { root.Delete(true); }
    });

    [TestMethod]
    [DataRow("ru", "Работа с 3D графикой", "3D-конструктор персонажей и постановка кадра", 1d, true)]
    [DataRow("en", "3D graphics", "3D character builder and scene staging", 2d, false)]
    public Task CardAndTagsKeepCallingPageAndHaveAccessibleLabels(string language, string group, string title,
        double scale, bool dark) => ScenarioNavigationTests.Sta(() =>
    {
        var navigation = ScenarioNavigationTests.Create(language, scale, dark);
        var requests = new List<string>();
        navigation.ScenarioRequested += requests.Add;
        navigation.SelectDirection(Creation);
        var localizer = new LocalizationService();
        localizer.Load(language);
        var editor = Get(Character3D);
        Assert.AreEqual(Creation, Get(Graphics3D).ParentId);
        Assert.AreEqual(group, localizer.T(Get(Graphics3D).TitleKey));
        Assert.AreEqual(Graphics3D, editor.ParentId);
        Assert.AreEqual("creation_images", Get(CharacterCards).ParentId);
        var card = ScenarioNavigationTests.LogicalDescendants(navigation).OfType<Button>()
            .Single(candidate => AutomationProperties.GetAutomationId(candidate) == "Navigation.character_3d");
        Assert.AreEqual(title, AutomationProperties.GetName(card));
        Assert.AreEqual(localizer.T(editor.DescriptionKey), AutomationProperties.GetHelpText(card));
        card.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        navigation.SelectDirection(Analysis);
        foreach (var tag in editor.Tags)
        {
            Assert.AreEqual(Character3D, GetTag(tag).TargetId);
            navigation.NavigateFromTag(GetTag(tag) with { TargetId = Sandbox });
            Assert.AreEqual(Analysis, navigation.SelectedDirectionId);
            Assert.IsFalse(navigation.ReturnFromScenario());
        }
        CollectionAssert.AreEqual(Enumerable.Repeat(Character3D, editor.Tags.Count + 1).ToArray(), requests);
        var catalog = new VoiceNotificationCatalog(new VoiceNotificationStore().Catalog(), language);
        Assert.AreEqual(2, catalog.Match(localizer.T("Character3D.Saved"))?.Group);
    });

    [TestMethod]
    public async Task AgentCanDiscoverTheScenarioWithoutProjectOrRenderAccess()
    {
        var info = JsonSerializer.SerializeToElement(await AgentTools.CallAsync("lopata_info", JsonSerializer.SerializeToElement(new { })), AgentProtocol.Json);
        var permission = info.GetProperty("character3D");
        Assert.AreEqual("catalog-only", permission.GetProperty("access").GetString());
        foreach (var field in new[] { "projectWrite", "render", "generate" }) Assert.IsFalse(permission.GetProperty(field).GetBoolean());
        CollectionAssert.AreEquivalent(Get(Character3D).Tags.ToArray(), info.GetProperty("mechanics").EnumerateArray()
            .Where(item => item.GetProperty("scenario").ValueEquals(Character3D)).Select(item => item.GetProperty("id").GetString()).ToArray());
    }

    private static byte[] Sheet()
    {
        using var bitmap = new SKBitmap(300, 240);
        using var canvas = new SKCanvas(bitmap);
        using var paint = new SKPaint();
        foreach (var (n, colour) in new[] { (0, SKColors.Red), (1, SKColors.Green), (2, SKColors.Blue) })
        {
            paint.Color = colour;
            canvas.DrawRect(100 * n, 0, 100, 240, paint);
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    [TestMethod]
    public void ReferenceFrameAndBrushUseNormalizedCoordinatesAndLocalAssets()
    {
        var image = new
        {
            asset = new string('a', 64) + ".png", name = "a", source = "image", role = "body",
            portrait = new { x = .3, y = 0, w = .2, h = .2 },
            views = new[] { new { x = 0, y = 0, w = 1, h = 1, side = "front", subject = 1, points = new { head = new { x = .5, y = .02 } } } },
            brush = new[] { new { x = .1, y = .1, size = .05, value = 2, stroke = 1 } }
        };
        void Check(params object[] entries) => Character3DTransfer.ValidateReferences(JsonSerializer.SerializeToElement(entries));
        Check(image);
        Assert.ThrowsExactly<InvalidDataException>(() => Check(image, image));
        Assert.ThrowsExactly<InvalidDataException>(() => Check(image with { asset = "https://invalid.invalid/p.png" }));
        Assert.ThrowsExactly<InvalidDataException>(() => Check(image with { portrait = image.portrait with { w = 3 } }));
        Assert.ThrowsExactly<InvalidDataException>(() => Check(image with { brush = [image.brush[0] with { size = 88 }] }));
        Assert.ThrowsExactly<InvalidDataException>(() => Check(image with { views = [image.views[0] with { subject = 0 }] }));
    }

    [TestMethod]
    public Task StageDeliveryPreservesOrderAndRejectsDuplicateOrStaleTarget() => ScenarioNavigationTests.Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("lopata-3d-stage-");
        try
        {
            var file = Path.Combine(root.FullName, "stage.png");
            var png = Sheet();
            File.WriteAllBytes(file, png);
            var origin = new CardShapeOrigin(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Convert.ToHexString(SHA256.HashData(png)));
            var store = new ProfessionalImageStore(Path.Combine(root.FullName, "art"));
            var project = store.Create("old", VisualComponents.Base);
            var basis = store.Import(project, file);
            var first = store.AddReference(project, file, "object", name: "lamp");
            var view = new ProfessionalImageView(store: store);
            var plan = view.PlanShape("new");
            Assert.AreEqual("old", plan.Title);
            Assert.AreEqual(3, plan.Index);
            Assert.AreEqual("lamp", plan.Inputs[1]);
            Assert.IsFalse(view.AcceptShape(file, "new", origin, plan with { Revision = 100 }));
            Assert.IsTrue(view.AcceptShape(file, "new", origin, plan));
            Assert.IsFalse(view.AcceptShape(file, "new", origin, plan));
            Assert.IsFalse(view.PlanShape("new").Fits);
            var after = store.Current()!;
            Assert.AreEqual(basis.Id, after.CurrentVersionId);
            Assert.IsEmpty(after.Candidates);
            Assert.HasCount(2, after.References);
            Assert.AreEqual(first.Id, after.References[0].Id);
            Assert.AreEqual("staging", after.References[1].Role);
            StringAssert.Contains(after.References[1].Name, origin.VersionId);
            var full = store.Create("full", VisualComponents.Turbo);
            var max = VisualComponents.ImageLimit(VisualComponents.Turbo);
            for (var i = 0; i < max; i++) store.AddReference(full, file, "object", name: $"ref-{i}");
            var other = new ProfessionalImageView(store: store);
            var blocked = other.PlanShape("other");
            Assert.AreEqual(max + 1, blocked.Index);
            Assert.IsFalse(blocked.Fits);
            Assert.IsFalse(other.AcceptShape(file, "other", origin, blocked));
            Assert.HasCount(max, store.Current()!.References);
            File.Delete(file);
            Assert.IsTrue(File.Exists(store.GetAssetPath(after, after.References[1])));
        }
        finally { root.Delete(true); }
    });

    [TestMethod]
    public Task ShortCreatesSeparateDraftWithoutStartingAnyJob() => ScenarioNavigationTests.Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("lopata-3d-shorts-");
        try
        {
            var store = new ShortsProjects(root.FullName);
            var draft = new ShortsDraft(Prompt: "Исходный замысел", Seconds: 12);
            var workspace = new ShortsControl(key => key, draft, store);
            var png = Sheet();
            var origin = new CardShapeOrigin(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), Convert.ToHexString(SHA256.HashData(png)));
            workspace.AcceptShape(png, "3D · Лист", origin);
            var projects = store.List();
            Assert.HasCount(2, projects);
            var active = store.LoadDraft();
            Assert.AreEqual("", active.Prompt);
            Assert.AreEqual(12, projects.Single(p => p.Workspace.Prompt == draft.Prompt).Workspace.Seconds);
            Assert.IsTrue(projects.All(p => p.Steps.Length == 0 && p.Workspace.JobId == null));
            var reference = active.Images.Single();
            StringAssert.Contains(reference.Path, origin.VersionId);
            CollectionAssert.AreEqual(png, File.ReadAllBytes(reference.Path));
        }
        finally { root.Delete(true); }
    });

    [TestMethod]
    public void LibrarySelectionCopiesOnlyChosenPicturesAndChecksTheirHashes()
    {
        var root = Directory.CreateTempSubdirectory("lopata-3d-library-");
        try
        {
            var library = new CharacterLibrary(root.FullName);
            var id = Guid.NewGuid().ToString("N");
            var bytes = Sheet();
            var main = new CharacterImage(Guid.NewGuid().ToString("N"), Convert.ToHexStringLower(SHA256.HashData(bytes)));
            var file = library.ImagePath(main);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
            var other = main with { Id = Guid.NewGuid().ToString("N") };
            var card = new CharacterCard(id, new(id, "Анна", "", "", "", [], [], ""), main, [other]);
            var selected = new CharacterSelection(card, [main]);
            var copy = Character3DTransfer.CopySelection(selected, library).Single();
            Assert.AreEqual($"library:{id}:{main.Id}", copy.SourceId);
            CollectionAssert.AreEqual(bytes, copy.Png);
            File.WriteAllBytes(file, [1]);
            Assert.ThrowsExactly<InvalidDataException>(() => Character3DTransfer.CopySelection(selected, library));
            CollectionAssert.AreEqual(bytes, copy.Png);
        }
        finally { root.Delete(true); }
    }

    [STATestMethod]
    public void EachShapeKeepsItsOwnBasisAndIgnoresPreviewUnlessAnOutfitIsExplicitlyAttached()
    {
        var root = Directory.CreateTempSubdirectory("lopata-3d-wardrobe-");
        try
        {
            using var storage = ManagedWorkStorage.Use(new(root.FullName, () => new()));
            var store = new CardStore(Path.Combine(root.FullName, "Фигуры и примерки"));
            var input = Path.Combine(root.FullName, "три ракурса.png");
            File.WriteAllBytes(input, Sheet());
            var project = Guid.NewGuid().ToString("N");
            var version = Guid.NewGuid().ToString("N");
            var (baseSheet, link) = Character3DTransfer.Prepare(input, project, version);
            using var bitmap = SKBitmap.Decode(baseSheet);
            Assert.AreEqual(SKColors.Red, bitmap.GetPixel(320, 540));
            Assert.AreEqual(SKColors.Green, bitmap.GetPixel(960, 540));
            Assert.AreEqual(SKColors.Blue, bitmap.GetPixel(1600, 540));
            var first = new CardProject { Name = "Версия 1", Age = 27, ShapeOrigin = link };
            Character3DTransfer.Save(store, first, baseSheet, "Основа");
            var repeat = Character3DTransfer.Prepare(input, project, version);
            Assert.AreEqual(first.Id, Character3DTransfer.Existing(store, repeat.Origin)!.Id);
            var next = link with { VersionId = Guid.NewGuid().ToString("N") };
            Assert.IsNull(Character3DTransfer.Existing(store, next));
            var second = new CardProject { Name = "Версия 2", Age = 27, ShapeOrigin = next };
            Character3DTransfer.Save(store, second, baseSheet, "Основа");
            var look = CardImages.Wardrobe(input, null);
            store.Add(first, new("jacket", "Пиджак", DateTimeOffset.UtcNow), look);
            var saved = store.Load(first.Id);
            var job = new CardWork(CardAction.Dress, store.Root, first.Id, first.Name, 27, false, new CardSource?[3],
                LookId: saved.SelectedId, Text: "Плащ");
            var refs = job.DressReferences(store, saved);
            Assert.AreEqual(CardStyleSource.None, refs.Source);
            CollectionAssert.AreEqual(baseSheet, File.ReadAllBytes(refs.Images.Single()));
            var sample = (job with { Sample = input }).DressReferences(store, saved);
            Assert.AreEqual(CardStyleSource.Sample, sample.Source);
            Assert.AreEqual(input, sample.Images[1]);
            var activeSample = (job with { Sample = job.Reference(store) }).DressReferences(store, saved);
            Assert.AreEqual(CardStyleSource.Sample, activeSample.Source);
            CollectionAssert.AreEqual(baseSheet, File.ReadAllBytes(activeSample.Images[0]));
            CollectionAssert.AreEqual(look, File.ReadAllBytes(activeSample.Images[1]));
            CollectionAssert.AreEqual(look, Character3DTransfer.CopyLook(store, first.Id, "jacket").Png);
            Assert.AreEqual(next, store.Load(second.Id).ShapeOrigin);
            Assert.HasCount(1, store.Load(second.Id).Looks);
            saved.ShapeOrigin = next;
            Assert.ThrowsExactly<InvalidOperationException>(() => store.Save(saved));
            Assert.AreEqual(link, store.Load(first.Id).ShapeOrigin);
            Assert.ThrowsExactly<InvalidDataException>(() => Character3DTransfer.Prepare(input, project, ".."));
            CollectionAssert.AreEqual(Sheet(), File.ReadAllBytes(input));
        }
        finally { root.Delete(true); }
    }
}
