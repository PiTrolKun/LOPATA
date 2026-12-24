using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls.ProfessionalImages;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameWorldTests
{
    [STATestMethod]
    public void ProjectImageModelPersistsIndependentlyOfUncommittedWorldChangesAndUpdatesAllNewImageJobs()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(fixture.File("profile"), () => new()));
        var draft = store.Create("Остров", "Автор");
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            ThrowingGamesProjectControl Open(ThrowingGameProject project) => new(key => key, () => { }, () => { },
                project, store, createExpansion: () => new(new(new(), 1, new DelegateModelUsageGuard(_ => true))));
            var page = Open(draft);
            const string id = "ThrowingGames.Project.ImageModel";
            var picker = Find<ComboBox>(page, id);
            Assert.AreEqual(draft.ImageModelId, picker.SelectedValue);
            Assert.AreEqual(2, picker.Items.Count);
            var create = (Func<ThrowingGameExpansion>)typeof(ThrowingGamesProjectControl)
                .GetField("_createExpansion", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(page)!;
            var previous = create();
            var expand = Find<CheckBox>(page, "ThrowingGames.World.ExpandWorld");
            expand.IsChecked = true;
            picker.SelectedValue = IdeogramSession.ModelId;
            PumpUntil(() => picker.IsEnabled);
            var saved = store.Load(draft.Id);
            Assert.AreEqual(IdeogramSession.ModelId, saved.ImageModelId);
            Assert.AreEqual(draft.WorldSettings, saved.WorldSettings);
            Assert.IsTrue(expand.IsChecked == true);
            Assert.AreEqual(draft.ImageModelId, previous.ImageModelId);
            var current = create();
            Assert.AreEqual(saved.ImageModelId, current.ImageModelId);
            Assert.AreEqual(saved.ImageModelId, current.CreatePerspectiveWork().ImageModelId);
            Assert.AreEqual(saved.ImageModelId, current.CreateProjectileTextureWork().ImageModelId);
            Assert.AreEqual(saved.ImageModelId, current.CreateRoundTargetImageWork().ImageModelId);
            Assert.AreEqual(saved.ImageModelId, current.CreatePartTextureWork().ImageModelId);
            Assert.AreEqual(saved.ImageModelId, current.CreateSideRepairWork().ImageModelId);
            var reopened = Find<ComboBox>(Open(saved), id);
            Assert.AreEqual(saved.ImageModelId, reopened.SelectedValue);
            reopened.SelectedValue = draft.ImageModelId;
            PumpUntil(() => reopened.IsEnabled);
            Assert.AreEqual(draft.ImageModelId, store.Load(draft.Id).ImageModelId);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
    }

    [STATestMethod]
    public void ProjectKeepsSetupWhenReturningFromTheWorldLayoutsAndReopensSavedWorld()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var source = fixture.File("island.png");
        WritePng(source);
        var bytes = File.ReadAllBytes(source);
        var store = new ThrowingGameProjects(new ManagedWorkStorage(fixture.File("profile"), () => new()));
        var draft = store.Create("Остров", "Автор");
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var page = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, draft, store, _ => source);
            page.Measure(new Size(1280, 720));
            page.Arrange(new Rect(0, 0, 1280, 720));
            page.UpdateLayout();

            var title = Find<TextBlock>(page, "ThrowingGames.Project.Title");
            var back = Find<Button>(page, "ThrowingGames.Project.Back");
            var footer = (WrapPanel)back.Parent;
            Assert.AreEqual("Остров", title.Text);
            Assert.AreEqual(new Point(0, 0), title.TranslatePoint(new Point(0, 0), page));
            Assert.AreEqual(0.7, footer.LayoutTransform.Value.M11);
            Assert.AreEqual(0.7, footer.LayoutTransform.Value.M22);
            Assert.AreEqual(0, footer.TranslatePoint(new Point(0, 0), page).X, 0.5);
            Assert.AreEqual(720, footer.TranslatePoint(new Point(0, footer.ActualHeight), page).Y, 0.5);

            var side = Find<RadioButton>(page, "ThrowingGames.World.PerspectiveSide");
            var top = Find<RadioButton>(page, "ThrowingGames.World.PerspectiveTop");
            var expand = Find<CheckBox>(page, "ThrowingGames.World.ExpandWorld");
            var correct = Find<CheckBox>(page, "ThrowingGames.World.CorrectPerspective");
            var refine = Find<CheckBox>(page, "ThrowingGames.World.RefineWithAi");
            var next = Find<Button>(page, "ThrowingGames.World.Next");
            var placeholder = Find<Border>(page, "ThrowingGames.Project.NextWorkspace");
            Assert.AreEqual(false, expand.IsChecked);
            Assert.AreEqual(false, correct.IsChecked);
            Assert.AreEqual(false, refine.IsChecked);
            Assert.IsFalse(next.IsEnabled);
            Assert.AreEqual(Visibility.Collapsed, placeholder.Visibility);
            side.IsChecked = true;
            top.IsChecked = true;
            Assert.AreEqual(false, side.IsChecked);
            Assert.IsFalse(next.IsEnabled);
            Click(Find<Button>(page, "ThrowingGames.World.ChooseImage"));
            PumpUntil(() => next.IsEnabled);
            Click(next);
            Assert.AreEqual(Visibility.Visible, placeholder.Visibility);
            Assert.IsNotNull(Find<Slider>(page, "ThrowingGames.Layout.ShovelSize"));
            Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(page).OfType<Button>()
                .Any(button => AutomationProperties.GetAutomationId(button) == "ThrowingGames.Layout.ExpandRight"));
            Assert.IsTrue(page.TryHandleBack());

            expand.IsChecked = true;
            correct.IsChecked = true;
            refine.IsChecked = true;
            Click(next);
            Assert.AreEqual(Visibility.Visible, placeholder.Visibility);
            Assert.IsNotNull(Find<ThrowingGamePerspectiveControl>(page, "ThrowingGames.Perspective.Editor"));
            Click(Find<Button>(page, "ThrowingGames.Project.StageNext"));
            Assert.IsNotNull(Find<Thumb>(page, "ThrowingGames.Layout.CameraFrame"));
            Assert.IsNotNull(Find<Button>(page, "ThrowingGames.Layout.ExpandRight"));
            Click(Find<Button>(page, "ThrowingGames.Project.StageNext"));
            Assert.IsTrue(StageShows(page, "ThrowingGames.World.RefineWithAi"));
            PumpUntil(() => Find<Button>(page, "ThrowingGames.Refine.Export").IsEnabled);
            Assert.IsTrue(page.TryHandleBack());
            Assert.IsNotNull(Find<Slider>(page, "ThrowingGames.Layout.ShovelSize"));
            Assert.IsTrue(page.TryHandleBack());
            Assert.IsNotNull(Find<ThrowingGamePerspectiveControl>(page, "ThrowingGames.Perspective.Editor"));
            Assert.IsTrue(page.TryHandleBack());
            Assert.AreEqual(Visibility.Collapsed, placeholder.Visibility);
            Assert.AreEqual(true, top.IsChecked);
            Assert.IsTrue(next.IsEnabled);
            Assert.AreEqual(true, expand.IsChecked);
            Assert.AreEqual(true, refine.IsChecked);
            Assert.AreEqual(new ThrowingGameWorldSettings(), store.Load(draft.Id).WorldSettings);

            var save = Find<Button>(page, "ThrowingGames.Project.Save");
            var status = Find<TextBlock>(page, "ThrowingGames.Project.Status");
            Click(save);
            PumpUntil(() => save.IsEnabled);
            Assert.AreEqual("ThrowingGames.Project.WorldSaved", status.Text);
            var saved = store.Load(draft.Id);
            Assert.AreEqual(new ThrowingGameWorldSettings(ThrowingGamePerspective.Top, true, true, true), saved.WorldSettings);
            Assert.AreEqual("Автор", saved.Provenance.Author);
            Assert.AreEqual("island.png", saved.WorldImageName);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source));
            var moved = fixture.File("moved-island.png");
            File.Move(source, moved);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(store.GetWorldImagePath(saved)!));

            var reopened = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, saved, store);
            Assert.AreEqual(true, Find<RadioButton>(reopened, "ThrowingGames.World.PerspectiveTop").IsChecked);
            Assert.AreEqual(true, Find<CheckBox>(reopened, "ThrowingGames.World.ExpandWorld").IsChecked);
            Assert.AreEqual(true, Find<CheckBox>(reopened, "ThrowingGames.World.CorrectPerspective").IsChecked);
            Assert.AreEqual(true, Find<CheckBox>(reopened, "ThrowingGames.World.RefineWithAi").IsChecked);
            Assert.AreEqual("island.png", Find<TextBlock>(reopened, "ThrowingGames.World.ImageName").Text);
            PumpUntil(() => Find<Button>(reopened, "ThrowingGames.World.Next").IsEnabled);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [STATestMethod]
    public void RefinementOpensTheDisplayedWorldAndKeepsAnEditableResult()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var source = fixture.File("original.png");
        var expanded = fixture.File("expanded.png");
        var overlay = fixture.File("imported.png");
        var changed = fixture.File("new-detail.png");
        WritePng(source, 8, 6);
        WritePng(expanded, 12, 6);
        WritePng(overlay, 24, 9);
        WritePng(changed, 12, 6, 200);
        var projects = new ThrowingGameProjects(new ManagedWorkStorage(fixture.File("profile"), () => new()));
        var game = projects.SaveWorld(projects.Create("Остров"),
            new(ThrowingGamePerspective.Side, ExpandWorld: true, RefineWithAi: true), source);
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var page = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, game, projects);
            var next = Find<Button>(page, "ThrowingGames.World.Next");
            PumpUntil(() => next.IsEnabled);
            Click(next);
            Find<ThrowingGameLayoutControl>(page, "ThrowingGames.Layout").ApplyExpansion(expanded, ThrowingGameExpansionDirection.Right);
            Click(Find<Button>(page, "ThrowingGames.Project.StageNext"));
            var export = Find<Button>(page, "ThrowingGames.Refine.Export");
            PumpUntil(() => export.IsEnabled);
            var editor = Find<ProfessionalImageView>(page, "ThrowingGames.Refine.Editor");
            foreach (var command in new[] { "Import", "Add", "Remove", "SelectMove" })
                Assert.IsTrue(Find<Button>(editor, "ThrowingGames.Refine." + command).IsEnabled);
            page.Measure(new Size(1440, 760));
            page.Arrange(new Rect(0, 0, 1440, 760));
            page.UpdateLayout();
            var save = Find<Button>(page, "ThrowingGames.Project.Save");
            var import = Find<Button>(editor, "ThrowingGames.Refine.Import");
            var add = Find<Button>(editor, "ThrowingGames.Refine.Add");
            var remove = Find<Button>(editor, "ThrowingGames.Refine.Remove");
            var select = Find<Button>(editor, "ThrowingGames.Refine.SelectMove");
            var canvas = Find<FrameworkElement>(editor, "ThrowingGames.Refine.Canvas");
            Assert.AreEqual(save.TranslatePoint(new Point(), page).X, export.TranslatePoint(new Point(), page).X, .5);
            Assert.IsTrue(export.TranslatePoint(new Point(), page).Y > save.TranslatePoint(new Point(), page).Y);
            Assert.IsTrue(import.TranslatePoint(new Point(), page).X < add.TranslatePoint(new Point(), page).X);
            Assert.IsTrue(add.TranslatePoint(new Point(), page).X < select.TranslatePoint(new Point(), page).X);
            Assert.IsTrue(import.TranslatePoint(new Point(0, import.ActualHeight), page).Y < canvas.TranslatePoint(new Point(), page).Y);
            foreach (var (button, sign) in new[] { (add, "+"), (remove, "−") })
            {
                var glyph = (TextBlock)button.Content;
                Assert.AreEqual(sign, glyph.Text);
                Assert.IsTrue(glyph.ActualWidth > 0 &&
                    button.ActualWidth - button.Padding.Left - button.Padding.Right - button.BorderThickness.Left - button.BorderThickness.Right >= glyph.DesiredSize.Width);
            }
            var scene = editor.SceneProject!;
            Assert.AreEqual(12, scene.CurrentVersion!.Width);
            Assert.AreEqual(scene.RootFolder, projects.FindSceneRefinement(game, expanded)!.RootFolder);
            Assert.IsNull(projects.FindSceneRefinement(game, source));

            var images = new ProfessionalImageStore(fixture.File("standalone"));
            var withLayer = images.ImportLayer(scene, overlay, keepCanvas: true);
            Assert.AreEqual((12, 6), (withLayer.Width, withLayer.Height));
            Assert.AreEqual(2, ProfessionalImageStore.LayersFor(withLayer).Count);
            var candidate = images.AddCandidate(scene, withLayer, changed,
                new("edit", "stand-model", "stand", "new detail"), new(1, 1, 2, 2));
            var shown = page.ViewSceneRefinementResultAsync(scene.RootFolder, candidate.Id, selection: false);
            PumpUntil(() => shown.IsCompleted);
            Assert.IsTrue(shown.GetAwaiter().GetResult());
            Click(Find<Button>(editor, "ProfessionalImage.AcceptFull"));
            Assert.AreEqual(candidate.Id, editor.SceneProject!.CurrentVersion!.CandidateId);

            Click(save);
            PumpUntil(() => save.IsEnabled);
            var saved = projects.Load(game.Id);
            var managedBasis = projects.GetExpandedWorldImagePath(saved)!;
            var savedScene = projects.FindSceneRefinement(saved, managedBasis)!;
            Assert.AreEqual(scene.RootFolder, savedScene.RootFolder);
            Assert.AreEqual(candidate.Id, savedScene.CurrentVersion!.CandidateId);
            var png = fixture.File("export.png");
            ProfessionalImageExport.Write(images, savedScene, savedScene.CurrentVersion!, png, null, "throwing-games/scene-refinement");
            StringAssert.Contains(PngTextMetadata.Read(png)["LOPATA"], "throwing-games/scene-refinement");

            var reopened = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, saved, projects);
            var reopen = reopened.ViewSceneRefinementResultAsync(savedScene.RootFolder, candidate.Id, selection: false);
            PumpUntil(() => reopen.IsCompleted);
            Assert.IsTrue(reopen.GetAwaiter().GetResult());
            Assert.AreEqual(candidate.Id, Find<ProfessionalImageView>(reopened, "ThrowingGames.Refine.Editor")
                .SceneProject!.CurrentVersion!.CandidateId);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [STATestMethod]
    public void RefinementKeepsAreaSelectionSeparateFromGeneratedObjectEdits()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var source = fixture.File("scene.png");
        var imported = fixture.File("imported.png");
        var overlay = fixture.File("generated.png");
        WritePng(source, 80, 60);
        WritePng(imported, 10, 10, 125);
        WritePng(overlay, 16, 12, 210, transparentBorder: true);
        var projects = new ThrowingGameProjects(new ManagedWorkStorage(fixture.File("profile"), () => new()));
        var game = projects.SaveWorld(projects.Create("Остров"), new(ThrowingGamePerspective.Side, RefineWithAi: true), source);
        var scene = projects.OpenSceneRefinement(game, projects.GetWorldImagePath(game)!);
        var images = new ProfessionalImageStore(fixture.File("standalone"));
        var withImport = images.ImportLayer(scene, imported, keepCanvas: true);
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var page = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, game, projects);
        var owner = new Window { Content = page, Width = 1100, Height = 760, ShowInTaskbar = false };
        try
        {
            owner.Show();
            var next = Find<Button>(page, "ThrowingGames.World.Next");
            PumpUntil(() => next.IsEnabled);
            Click(next);
            Click(Find<Button>(page, "ThrowingGames.Project.StageNext"));
            PumpUntil(() => Find<Button>(page, "ThrowingGames.Refine.Export").IsEnabled);
            var editor = Find<ProfessionalImageView>(page, "ThrowingGames.Refine.Editor");
            var select = Find<Button>(editor, "ThrowingGames.Refine.SelectMove");
            var add = Find<Button>(editor, "ThrowingGames.Refine.Add");
            var undo = Find<Button>(editor, "ThrowingGames.Refine.Undo");
            var redo = Find<Button>(editor, "ThrowingGames.Refine.Redo");
            var handles = Find<Canvas>(editor, "ProfessionalImage.TransformHandles");
            var canvas = Find<Grid>(editor, "ProfessionalImage.CanvasWorkSurface");
            const BindingFlags privateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            var region = typeof(ProfessionalImageView).GetField("_region", privateInstance)!;
            var area = new ProfessionalImageRegion(28, 12, 16, 12);

            Click(select);
            region.SetValue(editor, area);
            Call("DrawRegions");
            Click(add);
            owner.UpdateLayout();
            Assert.AreEqual(area, region.GetValue(editor));
            Assert.AreEqual(Visibility.Collapsed, handles.Visibility);
            Assert.AreEqual(withImport.Id, editor.SceneProject!.CurrentVersionId);

            var provenance = new ProfessionalImageProvenance("edit", "stand-model", "stand", "new object")
            {
                Parameters = new Dictionary<string, string> { ["editorPreset"] = "PlaceOverlay" }
            };
            var candidate = images.AddCandidate(scene, withImport, overlay, provenance, area, transparentLayer: true);
            var shown = page.ViewSceneRefinementResultAsync(scene.RootFolder, candidate.Id, selection: false);
            PumpUntil(() => shown.IsCompleted);
            Assert.IsTrue(shown.GetAwaiter().GetResult());
            Click(Find<Button>(editor, "ProfessionalImage.AcceptFull"));
            owner.UpdateLayout();
            var accepted = editor.SceneProject!.CurrentVersion!;
            Assert.AreEqual(candidate.Id, accepted.CandidateId);
            Assert.AreEqual(Visibility.Visible, handles.Visibility);

            Click(select);
            owner.UpdateLayout();
            Assert.AreEqual(Visibility.Collapsed, handles.Visibility);
            Assert.AreEqual(false, Call("SelectSceneObjectAt", At(4, 4)));
            Assert.AreEqual(false, Call("SelectSceneObjectAt", At(69, 47)));
            Assert.AreEqual(Visibility.Collapsed, handles.Visibility);
            Assert.AreEqual(true, Call("SelectSceneObjectAt", At(34, 17)));
            owner.UpdateLayout();
            Assert.AreEqual(Visibility.Visible, handles.Visibility);
            Assert.AreEqual(false, Call("BeginTransform", At(4, 4)));
            Assert.AreEqual(false, Call("BeginTransform", At(69, 47)));
            Assert.AreEqual(true, Call("BeginTransform", At(34, 17)));
            ((Task)Call("FinishTransform", At(44, 26))!).GetAwaiter().GetResult();

            var reopened = images.Open(scene.RootFolder, makeCurrent: false);
            var moved = reopened.CurrentVersion!;
            var generated = ProfessionalImageStore.LayersFor(accepted)[0];
            var movedLayers = ProfessionalImageStore.LayersFor(moved);
            Assert.AreEqual(accepted.Id, moved.ParentId);
            Assert.AreEqual(generated.Id, movedLayers[0].Id);
            Assert.AreEqual((39, 22), (movedLayers[0].X, movedLayers[0].Y));
            CollectionAssert.AreEqual(ProfessionalImageStore.LayersFor(withImport).ToArray(), movedLayers.Skip(1).ToArray());

            Assert.IsTrue(undo.IsEnabled);
            Click(undo);
            Assert.AreEqual(accepted.Id, editor.SceneProject!.CurrentVersionId);
            Assert.IsTrue(redo.IsEnabled);
            Click(redo);
            Assert.AreEqual(moved.Id, editor.SceneProject!.CurrentVersionId);

            owner.UpdateLayout();
            Assert.AreEqual(true, Call("SelectSceneObjectAt", At(44, 26)));
            var deleteKey = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(canvas)!,
                Environment.TickCount, Key.Delete) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            canvas.RaiseEvent(deleteKey);
            Assert.IsTrue(deleteKey.Handled);
            var deletedByKey = editor.SceneProject!.CurrentVersion!;
            CollectionAssert.AreEqual(ProfessionalImageStore.LayersFor(withImport).ToArray(),
                ProfessionalImageStore.LayersFor(deletedByKey).ToArray());
            Assert.IsFalse(redo.IsEnabled);
            Click(undo);
            Assert.AreEqual(moved.Id, editor.SceneProject!.CurrentVersionId);
            Assert.IsTrue(redo.IsEnabled);

            owner.UpdateLayout();
            Assert.AreEqual(true, Call("SelectSceneObjectAt", At(44, 26)));
            var deleteMenuItem = canvas.ContextMenu.Items.OfType<MenuItem>()
                .Single(item => AutomationProperties.GetAutomationId(item) == "ThrowingGames.Refine.DeleteObject");
            deleteMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            var deletedByMenu = editor.SceneProject!.CurrentVersion!;
            Assert.AreNotEqual(deletedByKey.Id, deletedByMenu.Id);
            CollectionAssert.AreEqual(ProfessionalImageStore.LayersFor(withImport).ToArray(),
                ProfessionalImageStore.LayersFor(deletedByMenu).ToArray());
            Assert.IsFalse(redo.IsEnabled);

            object? Call(string name, params object[] args) =>
                typeof(ProfessionalImageView).GetMethod(name, privateInstance)!.Invoke(editor, args);

            Point At(int x, int y)
            {
                var bounds = (Rect)Call("ImageScreenBounds")!;
                return new(bounds.Left + x * bounds.Width / 80, bounds.Top + y * bounds.Height / 60);
            }
        }
        finally
        {
            owner.Close();
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [STATestMethod]
    public void ExpansionShowsANewBandAndNativeFramesWithoutChangingTheSavedLayout()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var path = fixture.File("world.png");
        WritePng(path);
        var settings = new ThrowingGameLayout(ViewWidth: .75);
        var page = new ThrowingGameLayoutControl(key => key, path, settings, true, (_, _, _) => { });
        page.Measure(new Size(1120, 680));
        page.Arrange(new Rect(0, 0, 1120, 680));
        page.UpdateLayout();
        var band = Find<Canvas>(page, "ThrowingGames.Layout.ExpansionBand");
        var spinner = Find<FrameworkElement>(page, "ThrowingGames.Layout.ExpansionSpinner");
        Assert.AreEqual(Visibility.Collapsed, band.Visibility);
        page.SetBusy(true);
        page.BeginExpansionPreview(path, ThrowingGameExpansionDirection.Left, 100);
        Assert.AreEqual(Visibility.Visible, band.Visibility);
        Assert.AreEqual(Visibility.Visible, spinner.Visibility);
        Assert.IsTrue(band.Width > 0);
        Assert.AreEqual(0, band.Children.Count);
        Assert.AreEqual(settings, page.Layout);
        Assert.AreEqual(path, page.ImagePath);

        var frame = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 110, 180, 255 }, 4);
        page.ShowExpansionPreview(new ThrowingGameExpansionPreview(new Int32Rect(0, 0, 1, 1), frame));
        Assert.AreEqual(1, band.Children.Count);
        Assert.AreSame(frame, ((Image)band.Children[0]).Source);
        page.EndExpansionPreview();
        page.ShowExpansionPreview(new ThrowingGameExpansionPreview(new Int32Rect(0, 0, 1, 1), frame));
        Assert.AreEqual(0, band.Children.Count);
        Assert.AreEqual(Visibility.Collapsed, spinner.Visibility);
        Assert.AreEqual(settings, page.Layout);
    }

    [STATestMethod]
    public void UndoAndRedoRestoreTheSelectedWorldAndSaveItWithoutTheGenerationFile()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var source = fixture.File("original.png");
        var generated = fixture.File("generated.png");
        WritePng(source);
        WritePng(generated, 2);
        var output = File.ReadAllBytes(generated);
        var store = new ThrowingGameProjects(new ManagedWorkStorage(fixture.File("profile"), () => new()));
        var saved = store.SaveWorld(store.Create("Остров"), new(ThrowingGamePerspective.Side, ExpandWorld: true), source);
        var original = store.GetWorldImagePath(saved)!;
        var previousContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var page = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, saved, store);
            var next = Find<Button>(page, "ThrowingGames.World.Next");
            PumpUntil(() => next.IsEnabled);
            Click(next);
            var layout = Find<ThrowingGameLayoutControl>(page, "ThrowingGames.Layout");
            var undo = Find<Button>(layout, "ThrowingGames.Layout.Undo");
            var redo = Find<Button>(layout, "ThrowingGames.Layout.Redo");
            var save = Find<Button>(page, "ThrowingGames.Project.Save");
            Assert.IsFalse(undo.IsEnabled);
            Assert.IsFalse(redo.IsEnabled);

            var size = Find<Slider>(layout, "ThrowingGames.Layout.ShovelSize");
            size.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            size.Value = .12;
            size.Value = .15;
            Assert.IsFalse(undo.IsEnabled);
            size.RaiseEvent(new DragCompletedEventArgs(0, 0, false) { RoutedEvent = Thumb.DragCompletedEvent });
            Click(undo);
            Assert.AreEqual(saved.WorldLayout, layout.Layout);
            Click(redo);
            var before = layout.Layout;
            Assert.AreEqual(.15, before.ShovelSize);

            var accept = page.ViewExpansionAsync(new(saved.Id, original, original, ThrowingGameExpansionDirection.Left, generated));
            PumpUntil(() => accept.IsCompleted);
            Assert.IsTrue(accept.GetAwaiter().GetResult());
            var expanded = store.GetExpandedWorldImagePath(store.Load(saved.Id))!;
            Assert.AreEqual(expanded, layout.ImagePath);
            var after = layout.Layout;
            Assert.AreEqual(.5, after.ViewWidth);
            File.Delete(generated);

            Click(undo);
            Assert.AreEqual(original, layout.ImagePath);
            Assert.AreEqual(before, layout.Layout);
            var stale = page.ViewExpansionAsync(new(saved.Id, original, expanded, ThrowingGameExpansionDirection.Right, expanded));
            Assert.IsFalse(stale.GetAwaiter().GetResult());
            Click(save);
            PumpUntil(() => save.IsEnabled);
            Assert.IsNull(store.GetExpandedWorldImagePath(store.Load(saved.Id)));

            Click(redo);
            Assert.AreEqual(expanded, layout.ImagePath);
            Assert.AreEqual(after, layout.Layout);
            Click(save);
            PumpUntil(() => save.IsEnabled);
            var restored = store.Load(saved.Id);
            Assert.AreEqual(1L, restored.Scene["world"]!["expansionVersion"]!.GetValue<long>());
            Assert.AreEqual(after, restored.WorldLayout);
            CollectionAssert.AreEqual(output, File.ReadAllBytes(store.GetExpandedWorldImagePath(restored)!));

            Click(undo);
            size.Value = .1;
            Assert.IsFalse(redo.IsEnabled);
            Assert.AreEqual(original, layout.ImagePath);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previousContext);
        }
    }

    [STATestMethod]
    public void RejectedImageLeavesPreviousSavedWorldAndSceneFieldsInPlace()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var profile = fixture.File("profile");
        var store = new ThrowingGameProjects(new ManagedWorkStorage(profile, () => new()));
        var draft = store.Create("Остров");
        var manifest = Directory.EnumerateFiles(profile, "*.LOPATAGUN", SearchOption.AllDirectories).Single();
        var original = JsonNode.Parse(File.ReadAllText(manifest))!;
        original["scene"]!["future"] = 7;
        File.WriteAllText(manifest, original.ToJsonString());

        var source = fixture.File("world.png");
        WritePng(source);
        var previousSettings = new ThrowingGameWorldSettings(ThrowingGamePerspective.Side, CorrectPerspective: true);
        var saved = store.SaveWorld(draft, previousSettings, source);
        Assert.AreEqual(7, saved.Scene["future"]!.GetValue<int>());
        var snapshot = File.ReadAllBytes(manifest);
        var invalidSource = fixture.File("broken.png");
        File.WriteAllText(invalidSource, "invalid");

        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveWorld(saved, new(), invalidSource));
        CollectionAssert.AreEqual(snapshot, File.ReadAllBytes(manifest));
        Assert.AreEqual(previousSettings, store.Load(draft.Id).WorldSettings);
        Assert.IsTrue(File.Exists(store.GetWorldImagePath(saved)));
    }

    private static void WritePng(string path, int width = 1, int height = 1, byte blue = 80, bool transparentBorder = false)
    {
        var pixels = Enumerable.Repeat(new byte[] { blue, 110, 30, 255 }, width * height).SelectMany(pixel => pixel).ToArray();
        if (transparentBorder)
            for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                    if (x == 0 || y == 0 || x == width - 1 || y == height - 1)
                        pixels[(y * width + x) * 4 + 3] = 0;
        var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    private static T Find<T>(DependencyObject parent, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(parent).OfType<T>()
            .Single(item => AutomationProperties.GetAutomationId(item) == id);

    private static bool StageShows(ThrowingGamesProjectControl page, string key) =>
        ScenarioNavigationTests.LogicalDescendants(Find<Border>(page, "ThrowingGames.Project.NextWorkspace"))
            .OfType<TextBlock>().Any(text => text.Text == key);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PumpUntil(Func<bool> ready)
    {
        if (ready()) return;
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (ready() || elapsed.Elapsed >= TimeSpan.FromSeconds(5)) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(ready(), "The project screen did not finish updating.");
    }
}
