using System.IO;
using System.Windows;
using System.Windows.Media;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageTextTests
{
    [STATestMethod]
    public void StrokePositionsStayOnTheCanvasAndTextIsPersistedAsOneTransparentLayer()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-TextRaster-");
        try
        {
            var store = new ProfessionalImageStore(Path.Combine(stand.FullName, "projects"));
            var project = store.Create("Test text", ProfessionalImageExecutor.Profiles[0]);
            var basis = store.EnsureTextCanvas(project, 400, 220, "Blank");
            var text = new ProfessionalImageTextSpec("ЛЁД И ASH", "Georgia", 38);
            var area = new Rect(0, 0, basis.Width, basis.Height);
            var straight = ProfessionalImageTextRaster.Render(text, area, area.Size, Colors.White, new Point(25, 40));
            Assert.IsTrue(straight.Bounds.X >= 23 && straight.Bounds.Y >= 40);
            var curved = ProfessionalImageTextRaster.Render(text, area, area.Size, Colors.White,
                path: [new(30, 165), new(100, 130), new(200, 102), new(290, 128), new(370, 165)]);
            Assert.IsTrue(curved.Bounds.Height > straight.Bounds.Height);
            Assert.IsTrue(curved.Bounds.Fits(basis.Width, basis.Height));
            Assert.IsTrue(curved.Raster.Pixels.Where((_, index) => index % 4 == 3).Any(alpha => alpha == 0));
            var provenance = new ProfessionalImageProvenance("insert-text", "windows-typography", "local", text.Text);
            var added = store.AddTextLayer(project, basis, curved, provenance);
            var reopened = store.Open(project.RootFolder, makeCurrent: false);
            Assert.AreEqual(added.Id, reopened.CurrentVersionId);
            var layer = ProfessionalImageStore.LayersFor(reopened.CurrentVersion!).Single();
            Assert.AreEqual(text.Text, layer.Name);
            Assert.AreEqual(curved.Bounds.X, layer.X);
            Assert.AreEqual(curved.Bounds.Y, layer.Y);
            Assert.AreEqual(basis.Id, store.Undo(reopened)?.Id);
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public void TextDraftSurvivesReopeningAndOnlyTheMatchingJobClearsIt()
    {
        var stand = Directory.CreateTempSubdirectory("LOPATA-TextDraft-");
        try
        {
            var store = new ProfessionalImageStore(stand.FullName);
            var project = store.Create("Draft", ProfessionalImageExecutor.Profiles[0]);
            var basis = store.EnsureTextCanvas(project, 640, 480, "Blank");
            var settings = new ProfessionalImageTextDraft("ЛОПАТА [] LOPATA", null, 64.5, "Медные буквы");
            var draft = new ProfessionalImageTextAttempt(Guid.NewGuid().ToString("N"), basis.Id, settings,
                new Rect(21, 30, 590, 400), [new(22, 305), new(260, 223), new(581, 317)], true);
            store.SaveTextDraft(project, draft);

            var reopened = store.Open(project.RootFolder, makeCurrent: false);
            store.ClearTextDraft(reopened, Guid.NewGuid().ToString("N"));
            var recovered = store.LoadTextDraft(reopened);
            Assert.IsNotNull(recovered);
            Assert.AreEqual(draft.Id, recovered.Id);
            Assert.AreEqual(draft.BasisId, recovered.BasisId);
            Assert.AreEqual(settings, recovered.Settings);
            Assert.AreEqual(draft.Placement, recovered.Placement);
            CollectionAssert.AreEqual(draft.Path, recovered.Path);
            Assert.IsTrue(recovered.Smooth);
            store.ClearTextDraft(reopened, draft.Id);
            Assert.IsNull(store.LoadTextDraft(reopened));
        }
        finally { stand.Delete(recursive: true); }
    }

    [STATestMethod]
    public async Task LiveJoyTypeProducesATransparentLayerAndReopeningTheJobDoesNotDuplicateIt()
    {
        if (Environment.GetEnvironmentVariable("LOPATA_TEST_JOYTYPE") != "1")
            Assert.Inconclusive("An explicit local JoyType run is required.");
        Assert.IsTrue(ProfessionalImageJoyType.IsPrepared);
        var root = Path.Combine(AppDataPaths.ProjectRoot!, "_tmp", "professional-image-text-0960", "joytype-check", Guid.NewGuid().ToString("N"));
        var store = new ProfessionalImageStore(root);
        var project = store.Create("JoyType integration check", ProfessionalImageExecutor.Profiles[0]);
        var basis = store.EnsureTextCanvas(project, 640, 480, "Blank");
        var spec = new ProfessionalImageTextSpec("ЛЁД И ПЕПЕЛ", "Georgia", 67, "embossed antique gold foil, warm metallic highlights");
        var area = new Rect(0, 0, basis.Width, basis.Height);
        var pixels = ProfessionalImageTextRaster.Render(spec, area, area.Size, Colors.White,
            path: [new(50, 315), new(175, 240), new(320, 200), new(465, 240), new(590, 315)]);
        var work = new ProfessionalImageTextWork(store);
        var state = work.Capture(project, basis, pixels, spec, spec.Style!, spec.Text, true, "JoyType check");
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var applied = await work.RunAsync(state, timeout.Token);
        Assert.AreEqual(ProfessionalImageJoyType.ModelId, applied.Provenance?.ModelId);
        Assert.AreEqual(ProfessionalImageJoyType.ModelRevision, applied.Provenance?.ModelRevision);
        Assert.AreEqual(spec.Text, ProfessionalImageStore.LayersFor(applied).Single().Name);
        Assert.AreEqual(applied.Id, (await work.RunAsync(state, timeout.Token)).Id);
        var reopened = store.Open(project.RootFolder, makeCurrent: false);
        Assert.AreEqual(2, reopened.Versions.Count);
        Assert.AreEqual(applied.Id, reopened.CurrentVersionId);
    }
}
