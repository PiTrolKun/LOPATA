using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AIHub.Controls.ProfessionalImages;
using AIHub.Models;
using AIHub.Services.ImageLayers;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageLayerTests
{
    [TestMethod]
    public void LocalPencilAndExplicitPinPermissionPreserveTheirScopes()
    {
        using var stand = new LayerStand();
        var red = new byte[] { 0, 0, 255, 255 };
        var green = new byte[] { 0, 255, 0, 255 };
        var source = stand.Store.Import(stand.Project, stand.Png("original", red, red));
        var protectedArea = new ProfessionalImageRegion(0, 0, 1, 1);
        var pin = stand.Store.AddPin(stand.Project, protectedArea);
        var stroke = LayerMask.Build(4, bits => bits.SetAll(true));
        var painted = stand.Store.PaintPixels(stand.Project, source, stroke, new(0, 0, 2, 1), 0xFF00FF00, "Pencil");
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255, 0, 255, 0, 255 }, PixelRow(stand.Store.GetBitmap(stand.Project, painted)));
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255, 0, 0, 255, 255 }, PixelRow(stand.Store.GetBitmap(stand.Project, painted), 1));

        var authorized = stand.Provenance with { Parameters = new Dictionary<string, string> { ["allowPinnedSelection"] = "true" } };
        var edit = stand.Store.AddCandidate(stand.Project, painted, stand.Png("edit", green, green), authorized, protectedArea);
        var accepted = stand.Store.Accept(stand.Project, edit);
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 255, 0, 255, 0, 255 }, PixelRow(stand.Store.GetBitmap(stand.Project, accepted)));
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255, 0, 0, 255, 255 }, PixelRow(stand.Store.GetBitmap(stand.Project, accepted), 1));
        Assert.AreEqual(pin.Id, stand.Store.Open(stand.Project.RootFolder, makeCurrent: false).Pins.Single().Id);
    }

    [TestMethod]
    public void TranslucentPencilCompositesOverTheBaseAndInvisibleInkSkipsHistory()
    {
        using var stand = new LayerStand();
        byte[] red = [0, 0, 255, 255];
        var basis = stand.Store.Import(stand.Project, stand.Png("base", red, red));
        var stroke = LayerMask.Build(4, bits => bits[0] = true);
        Assert.AreEqual(basis.Id, stand.Store.PaintPixels(stand.Project, basis, stroke, null, 0x0000FF00, "Pencil").Id);

        var painted = stand.Store.PaintPixels(stand.Project, basis, stroke, null, 0x8000FF00, "Pencil");
        var layer = ProfessionalImageStore.LayersFor(painted)[0];
        var source = stand.Store.ReadMoveLayers(stand.Project, painted).Selected(layer.Id);
        Assert.IsNotNull(source);
        Assert.IsTrue(source.PixelAt(0, 0).SequenceEqual(new byte[] { 0, 255, 0, 128 }));
        CollectionAssert.AreEqual(new byte[] { 0, 128, 127, 255, 0, 0, 255, 255 },
            PixelRow(stand.Store.GetBitmap(stand.Project, painted)));
    }

    [TestMethod]
    public void CanvasPickFallsThroughToAnotherLayerAndMoveKeepsStackAndUndo()
    {
        using var stand = new LayerStand();
        var red = new byte[] { 0, 0, 255, 255 };
        var green = new byte[] { 0, 255, 0, 255 };
        var blue = new byte[] { 255, 0, 0, 255 };
        var clear = new byte[4];
        var basis = stand.Store.Import(stand.Project, stand.Png("base", red, red));
        var patch = stand.Store.AddCandidate(stand.Project, basis, stand.Png("patch", green, green), stand.Provenance, new(0, 0, 1, 1));
        var accepted = stand.Store.Accept(stand.Project, patch);
        var patchId = ProfessionalImageStore.LayersFor(accepted)[0].Id;
        var layered = stand.Store.ImportLayer(stand.Project, stand.Png("front", clear, blue));
        var top = ProfessionalImageStore.LayersFor(layered)[0].Id;

        var movement = stand.Store.ReadMoveLayers(stand.Project, layered);
        Assert.IsNull(movement.Selected(basis.Id));
        Assert.AreEqual(top, movement.Pick(1, 0, 1, patchId)?.Layer.Id);
        Assert.AreEqual(patchId, movement.Pick(-1, 0, 1, top)?.Layer.Id);
        var hit = movement.Pick(0, 0, 1, top);
        Assert.IsNotNull(hit);
        Assert.AreEqual(patchId, hit.Layer.Id);
        var trimmed = ProfessionalImageLayerMovement.Trim(hit);
        var target = new ProfessionalImageRegion(1, 0, 1, 1);
        var preview = ProfessionalImageStore.PreviewLayerMove(movement, trimmed, target);
        var moved = stand.Store.MoveLayerPixels(stand.Project, layered, trimmed, target);
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255, 255, 0, 0, 255 }, PixelRow(preview));
        CollectionAssert.AreEqual(PixelRow(preview), PixelRow(stand.Store.GetBitmap(stand.Project, moved)));
        CollectionAssert.AreEqual(new[] { top, patchId, basis.Id }, ProfessionalImageStore.LayersFor(moved).Select(layer => layer.Id).ToArray());

        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        var hidden = stand.Store.ChangeLayers(reopened, layers => ProfessionalImageLayerTree.SetVisibility(layers, Ids(top), false));
        CollectionAssert.AreEqual(new byte[] { 0, 0, 255, 255, 0, 255, 0, 255 }, PixelRow(stand.Store.GetBitmap(reopened, hidden)));
        Assert.AreEqual(moved.Id, stand.Store.Undo(reopened)?.Id);
        Assert.AreEqual(layered.Id, stand.Store.Undo(reopened)?.Id);
        stand.Store.AddPin(reopened, target);
        var error = Assert.ThrowsExactly<InvalidDataException>(() => stand.Store.MoveLayerPixels(reopened, layered, trimmed, target));
        Assert.AreEqual("ProfessionalImage.MoveLayerPinned", error.Message);
    }

    [TestMethod]
    public void LayerStretchKeepsItsIdentityAndRejectsAProtectedDestination()
    {
        using var stand = new LayerStand();
        var red = new byte[] { 0, 0, 255, 255 };
        var green = new byte[] { 0, 255, 0, 255 };
        var basis = stand.Store.Import(stand.Project, stand.Png("base", red, red));
        var current = stand.Store.ImportLayer(stand.Project, stand.Png("subject", green, new byte[4]));
        var leaf = ProfessionalImageStore.LayersFor(current)[0];
        var picked = stand.Store.ReadMoveLayers(stand.Project, current).Selected(leaf.Id)!;
        var source = ProfessionalImageLayerMovement.Trim(picked);
        var stretched = ProfessionalImageTransform.Transform(source, new(0, 0, 2, 2), 0, 2, 2);
        var pin = stand.Store.AddPin(stand.Project, new(1, 0, 1, 1));
        var rejected = Assert.ThrowsExactly<InvalidDataException>(
            () => stand.Store.CommitLayerTransform(stand.Project, current, source, stretched));
        Assert.AreEqual("ProfessionalImage.MoveLayerPinned", rejected.Message);
        Assert.IsTrue(stand.Store.RemovePin(stand.Project, pin.Id));
        var version = stand.Store.CommitLayerTransform(stand.Project, current, source, stretched);
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 255, 0, 255, 0, 255 }, PixelRow(stand.Store.GetBitmap(stand.Project, version)));
        CollectionAssert.AreEqual(new[] { leaf.Id, basis.Id }, ProfessionalImageStore.LayersFor(version).Select(layer => layer.Id).ToArray());
        var reopened = stand.Store.Open(stand.Project.RootFolder, makeCurrent: false);
        Assert.AreEqual(current.Id, stand.Store.Undo(reopened)?.Id);
    }

    [TestMethod]
    public void WarpBaselinePersistsAcrossStrokesAndReopenAndResetsAfterTransform()
    {
        using var stand = new LayerStand();
        byte[] red = [0, 0, 255, 255];
        byte[] blue = [255, 0, 0, 255];
        var basis = stand.Store.Import(stand.Project, stand.Png("base", red, blue));
        var leafId = ProfessionalImageStore.LayersFor(basis).Single().Id;
        var first = Commit(stand.Project, basis, 64, localWarp: true);
        var second = Commit(stand.Project, first, 128, localWarp: true);
        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        var withOverlay = stand.Store.ImportLayer(reopened, stand.Png("overlay", blue, red));
        var withOverlayLeaf = ProfessionalImageStore.LayersFor(withOverlay).Single(layer => layer.Id == leafId);
        var baseline = stand.Store.ReadWarpBaseline(reopened, withOverlay, withOverlayLeaf);

        Assert.AreEqual(basis.Id, second.Provenance?.Parameters["baselineVersionId"]);
        Assert.IsNotNull(baseline);
        Assert.IsTrue(baseline.PixelAt(0, 0).SequenceEqual(red));
        Assert.IsTrue(baseline.PixelAt(1, 0).SequenceEqual(blue));

        var transformed = Commit(reopened, withOverlay, 192, localWarp: false);
        var transformedLeaf = ProfessionalImageStore.LayersFor(transformed).Single(layer => layer.Id == leafId);
        Assert.IsNull(stand.Store.ReadWarpBaseline(reopened, transformed, transformedLeaf));

        ProfessionalImageVersion Commit(ProfessionalImageProject project, ProfessionalImageVersion version, byte channel, bool localWarp)
        {
            var before = stand.Store.ReadMoveLayers(project, version).Selected(leafId, includeWhole: true);
            Assert.IsNotNull(before);
            var pixels = (byte[])before.Raster.Pixels.Clone();
            pixels[0] = channel;
            var edited = before with { Raster = before.Raster with { Pixels = pixels } };
            return stand.Store.CommitLayerTransform(project, version, before, edited, localWarp);
        }
    }

    [TestMethod]
    public void TransparentVariantRemainsSeparateAcrossGroupingReorderingUndoAndExport()
    {
        using var stand = new LayerStand();
        var basis = stand.Store.Import(stand.Project, stand.Png("base", [0, 0, 255, 255], [0, 0, 255, 255]));
        var transparent = stand.Png("leaf", [0, 255, 0, 255], [0, 0, 0, 0]);
        var candidate = stand.Store.AddCandidate(stand.Project, null, transparent, stand.Provenance, transparentLayer: true);
        var view = stand.Store.PreviewAcceptance(stand.Project, candidate);
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 255, 0, 0, 255, 255 }, PixelRow(view.Bitmap));
        var layered = stand.Store.Accept(stand.Project, candidate);
        var top = ProfessionalImageStore.LayersFor(layered)[0];
        Assert.AreEqual(basis.Id, layered.ParentId);
        Assert.AreEqual(basis.Id, ProfessionalImageStore.LayersFor(layered)[1].Id);
        Assert.IsNull(top.Replace);

        var firstGroup = Guid.NewGuid().ToString("N");
        var outerGroup = Guid.NewGuid().ToString("N");
        stand.Store.ChangeLayers(stand.Project, layers => ProfessionalImageLayerTree.Group(layers, Ids(top.Id, basis.Id), firstGroup, "Pair"));
        var propLayer = stand.Store.ImportLayer(stand.Project, stand.Png("prop", [255, 0, 0, 255], [0, 0, 0, 0]));
        var prop = ProfessionalImageStore.LayersFor(propLayer)[0].Id;
        var nested = stand.Store.ChangeLayers(stand.Project,
            layers => ProfessionalImageLayerTree.Group(layers, Ids(prop, firstGroup), outerGroup, "Scene"));
        var reopened = stand.Store.Open(stand.Project.Folder, makeCurrent: false);
        Assert.AreEqual(nested.Id, reopened.CurrentVersionId);
        var tree = ProfessionalImageStore.LayersFor(reopened.CurrentVersion!);
        var entries = ProfessionalImageLayerTree.Entries(tree).ToArray();
        Assert.AreEqual(2, entries.Single(entry => entry.Layer.Id == top.Id).Depth);
        Assert.AreSame(tree, ProfessionalImageLayerTree.Move(tree, Ids(outerGroup), firstGroup, ProfessionalImageLayerDrop.Inside));

        stand.Store.ChangeLayers(reopened,
            layers => ProfessionalImageLayerTree.Move(layers, Ids(top.Id), outerGroup, ProfessionalImageLayerDrop.Before));
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 255, 0, 0, 255, 255 }, PixelRow(stand.Store.GetBitmap(reopened, reopened.CurrentVersion!)));
        stand.Store.ChangeLayers(reopened, layers => ProfessionalImageLayerTree.Ungroup(layers, Ids(outerGroup, firstGroup)));
        Assert.HasCount(3, ProfessionalImageStore.LayersFor(reopened.CurrentVersion!));
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 255, 0, 0, 255, 255 }, PixelRow(stand.Store.GetBitmap(reopened, reopened.CurrentVersion!)));
        var withoutBasis = stand.Store.ChangeLayers(reopened,
            layers => ProfessionalImageLayerTree.SetVisibility(layers, Ids(basis.Id), false));
        var output = Path.Combine(stand.Folder, "export.png");
        ProfessionalImageExport.Write(stand.Store, reopened, withoutBasis, output, null);
        var exported = BitmapDecoder.Create(new Uri(output), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 255, 0, 0, 0, 0 }, PixelRow(exported));
        var undone = stand.Store.Undo(reopened)!;
        Assert.IsTrue(ProfessionalImageStore.LayersFor(undone).Single(layer => layer.Id == basis.Id).Visible);
    }

    [TestMethod]
    public void OpaqueAndEmptyOutputsAreRejectedAndSelectedTransparencyRespectsPins()
    {
        using var stand = new LayerStand();
        var red = new byte[] { 0, 0, 255, 255 };
        var green = new byte[] { 0, 255, 0, 255 };
        var empty = new byte[] { 0, 0, 0, 0 };
        var basis = stand.Store.Import(stand.Project, stand.Png("base", red, red));
        foreach (var bad in new[] { stand.Png("opaque", red, green), stand.Png("empty", empty, empty) })
        {
            var error = Assert.ThrowsExactly<BackgroundOperationFailedException>(() =>
                stand.Store.AddCandidate(stand.Project, basis, bad, stand.Provenance, transparentLayer: true));
            Assert.AreEqual("ProfessionalImage.TransparencyMissing", error.Message);
        }
        Assert.HasCount(0, stand.Project.Candidates);
        stand.Store.AddPin(stand.Project, new(0, 1, 1, 1));
        var candidate = stand.Store.AddCandidate(stand.Project, basis, stand.Png("isolated", green, [64, 16, 55, 6]),
            stand.Provenance, transparentLayer: true);
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 255, 0, 0, 0, 0 }, PixelRow(stand.Store.GetBitmap(stand.Project, candidate)));
        var accepted = stand.Store.Accept(stand.Project, candidate);
        Assert.AreEqual(1, accepted.ProtectedPixels);
        var top = ProfessionalImageStore.LayersFor(accepted)[0];
        stand.Store.ChangeLayers(stand.Project, layers => ProfessionalImageLayerTree.SetVisibility(layers, Ids(basis.Id), false));
        var result = stand.Store.GetBitmap(stand.Project, stand.Project.CurrentVersion!);
        CollectionAssert.AreEqual(new byte[] { 0, 255, 0, 255, 0, 0, 0, 0 }, PixelRow(result));
        CollectionAssert.AreEqual(new byte[8], PixelRow(result, 1));
        Assert.IsNull(top.Replace);
    }

    [STATestMethod]
    public void SelectingMoveShowsLayerOutlineAndPromptUsesBuiltInSpelling()
    {
        using var stand = new LayerStand();
        var red = new byte[] { 0, 0, 255, 255 };
        stand.Store.Import(stand.Project, stand.Png("base", red, red));
        stand.Store.ImportLayer(stand.Project, stand.Png("moon", [255, 255, 255, 255], new byte[4]));
        var view = new ProfessionalImageView(key => key == "ProfessionalImage.PromptSpellingLanguage" ? "ru" : key, store: stand.Store);
        var nodes = ScenarioNavigationTests.LogicalDescendants(view).ToArray();
        var prompt = nodes.OfType<TextBox>().Single(box => AutomationProperties.GetName(box) == "ProfessionalImage.Prompt");
        var move = nodes.OfType<RadioButton>().Single(button => AutomationProperties.GetAutomationId(button) == "ProfessionalImage.MouseMoveObject");
        var outline = nodes.OfType<System.Windows.Shapes.Path>().Single(shape =>
            AutomationProperties.GetAutomationId(shape) == "ProfessionalImage.LayerMoveOutline");
        var list = nodes.OfType<ListBox>().Single(box => AutomationProperties.GetAutomationId(box) == "ProfessionalImage.LayerItems");
        var owner = new Window { Content = view, Width = 960, Height = 620, ShowInTaskbar = false };
        try
        {
            owner.Show();
            owner.UpdateLayout();
            Assert.IsTrue(SpellCheck.GetIsEnabled(prompt));
            Assert.AreEqual("ru-ru", prompt.Language.IetfLanguageTag);
            list.SelectedIndex = 1;
            Assert.AreEqual(Visibility.Collapsed, outline.Visibility);
            move.IsChecked = true;
            owner.UpdateLayout();
            Assert.AreEqual(Visibility.Visible, outline.Visibility);
            Assert.IsTrue(outline.Data.Bounds.Width > 0);
        }
        finally { owner.Close(); }
    }

    [STATestMethod]
    public void CanvasCtrlSelectionMovesTwoLayersTogetherAndUndoRestoresBoth()
    {
        using var stand = new LayerStand();
        var basis = stand.Store.EnsureTextCanvas(stand.Project, 60, 40, "Canvas");
        var pixels = Enumerable.Repeat((byte)255, 4 * 4 * 4).ToArray();
        var first = stand.Store.AddTextLayer(stand.Project, basis,
            new(new LayerSource("First", [], 4, 4, pixels), new(8, 9, 4, 4)), stand.Provenance);
        var before = stand.Store.AddTextLayer(stand.Project, first,
            new(new LayerSource("Second", [], 4, 4, pixels), new(29, 9, 4, 4)), stand.Provenance);
        var view = new ProfessionalImageView(key => key, store: stand.Store);
        var owner = new Window { Content = view, Width = 960, Height = 620, ShowInTaskbar = false };
        try
        {
            owner.Show();
            var nodes = ScenarioNavigationTests.LogicalDescendants(view).ToArray();
            var move = nodes.OfType<RadioButton>().Single(button => AutomationProperties.GetAutomationId(button) == "ProfessionalImage.MouseMoveObject");
            var outline = nodes.OfType<System.Windows.Shapes.Path>().Single(shape => AutomationProperties.GetAutomationId(shape) == "ProfessionalImage.LayerMoveOutline");
            var list = nodes.OfType<ListBox>().Single(box => AutomationProperties.GetAutomationId(box) == "ProfessionalImage.LayerItems");
            move.IsChecked = true;
            owner.UpdateLayout();
            var image = (Rect)Call("ImageScreenBounds")!;
            Point At(int x, int y) => new(image.Left + x * image.Width / 60, image.Top + y * image.Height / 40);

            Assert.IsTrue((bool)Call("BeginLayerDrag", At(9, 10), true)!);
            Assert.IsTrue((bool)Call("BeginLayerDrag", At(30, 10), true)!);
            Assert.HasCount(2, list.SelectedItems);
            Assert.AreEqual(2, ((GeometryGroup)outline.Data).Children.Count);
            Assert.IsTrue((bool)Call("BeginLayerDrag", At(30, 10), true)!);
            Assert.HasCount(1, list.SelectedItems);
            Assert.IsTrue((bool)Call("BeginLayerDrag", At(30, 10), true)!);
            Assert.IsTrue((bool)Call("BeginLayerDrag", At(9, 10), false)!);
            Call("DragLayer", At(15, 15));
            Call("EndLayerDrag", At(15, 15));

            var saved = stand.Store.Open(stand.Project.RootFolder, makeCurrent: false);
            var after = saved.CurrentVersion!;
            Assert.AreEqual(before.Id, after.ParentId);
            CollectionAssert.AreEqual(new[] { (35, 14), (14, 14) },
                ProfessionalImageStore.LayersFor(after).Select(layer => (layer.X, layer.Y)).ToArray());
            Assert.HasCount(2, list.SelectedItems);
            Assert.AreEqual(before.Id, stand.Store.Undo(saved)?.Id);

            var lookup = stand.Store.ReadMoveLayers(saved, before);
            var layers = lookup.SelectedLayers(Ids(ProfessionalImageStore.LayersFor(before).Select(layer => layer.Id).ToArray()));
            var pin = stand.Store.AddPin(saved, new(35, 14, 1, 1));
            var error = Assert.ThrowsExactly<InvalidDataException>(() => stand.Store.MoveLayers(saved, before, layers, 6, 5));
            Assert.AreEqual("ProfessionalImage.MoveLayerPinned", error.Message);
            Assert.AreEqual(before.Id, saved.CurrentVersionId);
            Assert.IsTrue(stand.Store.RemovePin(saved, pin.Id));
        }
        finally { owner.Close(); }

        object? Call(string name, params object[] args) =>
            typeof(ProfessionalImageView).GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(view, args);
    }

    [STATestMethod]
    public void LayerBoxSelectsBothOverlappingLayersAndKeepsTheSelectionInMoveMode()
    {
        using var stand = new LayerStand();
        var basis = stand.Store.EnsureTextCanvas(stand.Project, 60, 40, "Canvas");
        var background = Add(basis, "Background", new(0, 0, 60, 40));
        var first = Add(background, "First", new(8, 9, 24, 9));
        var second = Add(first, "Second", new(10, 11, 22, 9));
        var current = Add(second, "Outside", new(42, 11, 6, 8));
        var view = new ProfessionalImageView(key => key, store: stand.Store);
        var owner = new Window { Content = view, Width = 960, Height = 620, ShowInTaskbar = false };
        try
        {
            owner.Show();
            var nodes = ScenarioNavigationTests.LogicalDescendants(view).ToArray();
            var select = nodes.OfType<RadioButton>().Single(button => AutomationProperties.GetAutomationId(button) == "ProfessionalImage.MouseSelect");
            var mode = select.ContextMenu!.Items.OfType<MenuItem>().Single(item =>
                AutomationProperties.GetAutomationId(item) == "ProfessionalImage.MouseSelect.Menu.ModeLayerBox");
            mode.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.IsTrue(mode.IsChecked);
            owner.UpdateLayout();
            var list = nodes.OfType<ListBox>().Single(box => AutomationProperties.GetAutomationId(box) == "ProfessionalImage.LayerItems");
            var marquee = nodes.OfType<System.Windows.Shapes.Path>().Single(shape => AutomationProperties.GetAutomationId(shape) == "ProfessionalImage.LayerBoxOutline");
            var outline = nodes.OfType<System.Windows.Shapes.Path>().Single(shape => AutomationProperties.GetAutomationId(shape) == "ProfessionalImage.LayerMoveOutline");
            var image = (Rect)Call("ImageScreenBounds")!;
            Point At(int x, int y) => new(image.Left + x * image.Width / 60, image.Top + y * image.Height / 40);
            var overlap = At(16, 14);

            Assert.IsTrue((bool)Call("BeginLayerBox", overlap, false)!);
            Call("EndLayerBox", overlap);
            Assert.HasCount(2, list.SelectedItems);
            Assert.AreEqual(2, ((GeometryGroup)outline.Data).Children.Count);
            var pointSelection = list.SelectedItems.Cast<object>().ToArray();

            // A surrounding drag reaches both overlapping layers while leaving the background and nearby layer out.
            var corner = At(34, 22);
            Assert.IsTrue((bool)Call("BeginLayerBox", At(6, 7), false)!);
            Call("DragLayerBox", corner);
            Assert.AreEqual(Visibility.Visible, marquee.Visibility);
            Call("EndLayerBox", corner);
            Assert.AreEqual(Visibility.Collapsed, marquee.Visibility);
            CollectionAssert.AreEquivalent(pointSelection, list.SelectedItems.Cast<object>().ToArray());
            Assert.AreEqual(current.Id, stand.Store.Open(stand.Project.RootFolder, makeCurrent: false).CurrentVersionId);

            nodes.OfType<RadioButton>().Single(button => AutomationProperties.GetAutomationId(button) == "ProfessionalImage.MouseMoveObject").IsChecked = true;
            CollectionAssert.AreEquivalent(pointSelection, list.SelectedItems.Cast<object>().ToArray());
            Assert.IsTrue((bool)Call("BeginLayerDrag", overlap, false)!);
            Call("EndLayerDrag", At(19, 18));
            var layers = ProfessionalImageStore.LayersFor(stand.Store.Open(stand.Project.RootFolder, makeCurrent: false).CurrentVersion!);
            CollectionAssert.AreEqual(new[] { (42, 11), (13, 15), (11, 13), (0, 0) }, layers.Select(layer => (layer.X, layer.Y)).ToArray());
        }
        finally { owner.Close(); }

        ProfessionalImageVersion Add(ProfessionalImageVersion previous, string name, ProfessionalImageRegion bounds) =>
            stand.Store.AddTextLayer(stand.Project, previous,
                new(new LayerSource(name, [], bounds.Width, bounds.Height,
                    Enumerable.Repeat((byte)255, bounds.Width * bounds.Height * 4).ToArray()), bounds), stand.Provenance);

        object? Call(string name, params object[] args) =>
            typeof(ProfessionalImageView).GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(view, args);
    }

    [STATestMethod]
    public void PickingOneNestedChildSelectsAndMovesTheWholeGroupIncludingHiddenLayers()
    {
        using var stand = new LayerStand();
        var basis = stand.Store.EnsureTextCanvas(stand.Project, 70, 50, "Canvas");
        var first = Add(basis, "First", new(8, 9, 4, 4));
        var second = Add(first, "Second", new(26, 9, 4, 4));
        var third = Add(second, "Hidden", new(13, 24, 4, 4));
        var ids = ProfessionalImageStore.LayersFor(third).Select(layer => layer.Id).ToArray();
        var inner = Guid.NewGuid().ToString("N");
        var outer = Guid.NewGuid().ToString("N");
        var grouped = stand.Store.ChangeLayers(stand.Project, layers =>
        {
            var hidden = ProfessionalImageLayerTree.SetVisibility(layers, Ids(ids[0]), false);
            var nested = ProfessionalImageLayerTree.Group(hidden, Ids(ids[1], ids[2]), inner, "Inner");
            return ProfessionalImageLayerTree.Group(nested, Ids(ids[0], inner), outer, "Outer");
        });
        var view = new ProfessionalImageView(key => key, store: stand.Store);
        var owner = new Window { Content = view, Width = 960, Height = 620, ShowInTaskbar = false };
        try
        {
            owner.Show();
            var nodes = ScenarioNavigationTests.LogicalDescendants(view).ToArray();
            var list = nodes.OfType<ListBox>().Single(box => AutomationProperties.GetAutomationId(box) == "ProfessionalImage.LayerItems");
            var outline = nodes.OfType<System.Windows.Shapes.Path>().Single(shape => AutomationProperties.GetAutomationId(shape) == "ProfessionalImage.LayerMoveOutline");
            nodes.OfType<RadioButton>().Single(button => AutomationProperties.GetAutomationId(button) == "ProfessionalImage.MouseMoveObject").IsChecked = true;
            owner.UpdateLayout();
            var image = (Rect)Call("ImageScreenBounds")!;
            Point At(int x, int y) => new(image.Left + x * image.Width / 70, image.Top + y * image.Height / 50);

            Assert.IsTrue((bool)Call("BeginLayerBox", At(7, 8), false)!);
            Call("EndLayerBox", At(13, 14));
            Assert.HasCount(1, list.SelectedItems);
            Assert.AreSame(list.Items[0], list.SelectedItem);
            Assert.HasCount(1, ((GeometryGroup)outline.Data).Children);
            Assert.IsTrue((bool)Call("BeginLayerDrag", At(27, 10), true)!);
            Assert.HasCount(0, list.SelectedItems);
            Assert.IsTrue((bool)Call("BeginLayerDrag", At(9, 10), false)!);
            Call("EndLayerDrag", At(15, 13));

            var saved = stand.Store.Open(stand.Project.RootFolder, makeCurrent: false);
            var moved = saved.CurrentVersion!;
            Assert.AreEqual(grouped.Id, moved.ParentId);
            var tree = ProfessionalImageLayerTree.Entries(ProfessionalImageStore.LayersFor(moved)).ToArray();
            Assert.AreEqual(outer, tree[0].Layer.Id);
            Assert.AreEqual(outer, tree.Single(entry => entry.Layer.Id == inner).Parent);
            var leaves = tree.Where(entry => !entry.Layer.IsGroup).Select(entry => entry.Layer).ToArray();
            CollectionAssert.AreEqual(ids, leaves.Select(layer => layer.Id).ToArray());
            CollectionAssert.AreEqual(new[] { (19, 27), (32, 12), (14, 12) }, leaves.Select(layer => (layer.X, layer.Y)).ToArray());
            Assert.IsFalse(leaves[0].Visible);

            nodes.OfType<RadioButton>().Single(button => AutomationProperties.GetAutomationId(button) == "ProfessionalImage.TransformTool").IsChecked = true;
            owner.UpdateLayout();
            image = (Rect)Call("ImageScreenBounds")!;
            // Stretch the single right handle for the entire group.
            Assert.IsTrue((bool)Call("BeginTransform", At(36, 14))!);
            Call("FinishTransform", At(58, 14));
            saved = stand.Store.Open(stand.Project.RootFolder, makeCurrent: false);
            var stretched = saved.CurrentVersion!;
            Assert.AreEqual(moved.Id, stretched.ParentId);
            var transformed = ProfessionalImageLayerTree.Entries(ProfessionalImageStore.LayersFor(stretched))
                .Where(entry => !entry.Layer.IsGroup).Select(entry => entry.Layer).ToArray();
            CollectionAssert.AreEqual(new[] { (24, 27), (50, 12), (14, 12) }, transformed.Select(layer => (layer.X, layer.Y)).ToArray());
            Assert.IsTrue(transformed.All(layer => layer.Asset?.Width == 8));
            Assert.AreEqual(moved.Id, stand.Store.Undo(saved)?.Id);
        }
        finally { owner.Close(); }

        ProfessionalImageVersion Add(ProfessionalImageVersion previous, string name, ProfessionalImageRegion bounds) =>
            stand.Store.AddTextLayer(stand.Project, previous,
                new(new LayerSource(name, [], bounds.Width, bounds.Height,
                    Enumerable.Repeat((byte)255, bounds.Width * bounds.Height * 4).ToArray()), bounds), stand.Provenance);

        object? Call(string name, params object[] args) =>
            typeof(ProfessionalImageView).GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .Invoke(view, args);
    }

    [STATestMethod]
    public void RightPanelSplitterChangesWidthInBothDirections()
    {
        using var stand = new LayerStand();
        var view = new ProfessionalImageView(key => key, store: stand.Store);
        view.Measure(new Size(960, 640));
        view.Arrange(new Rect(0, 0, 960, 640));
        var root = (Grid)view.Content;
        var splitter = root.Children.OfType<GridSplitter>().Single(s => AutomationProperties.GetAutomationId(s) == "ProfessionalImage.RightPanelSplitter");
        var column = Grid.GetColumn(splitter);
        var panel = root.ColumnDefinitions[column + 1];
        var canvas = root.ColumnDefinitions[column - 1];
        var initialPanel = panel.ActualWidth;
        var initialCanvas = canvas.ActualWidth;
        Drag(-100);
        Assert.AreEqual(initialPanel + 100, panel.ActualWidth, 1);
        Assert.AreEqual(initialCanvas - 100, canvas.ActualWidth, 1);
        Drag(100);
        Assert.AreEqual(initialPanel, panel.ActualWidth, 1);
        Drag(-400);
        Assert.AreEqual(panel.MaxWidth, panel.ActualWidth, 1);
        view.Measure(new Size(700, 640));
        view.Arrange(new Rect(0, 0, 700, 640));
        view.UpdateLayout();
        Assert.AreEqual(panel.MaxWidth, panel.ActualWidth, 1);
        Assert.IsTrue(canvas.ActualWidth >= canvas.MinWidth);

        void Drag(double change)
        {
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragStartedEventArgs(0, 0)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragStartedEvent });
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragDeltaEventArgs(change, 0)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragDeltaEvent });
            splitter.RaiseEvent(new System.Windows.Controls.Primitives.DragCompletedEventArgs(change, 0, false)
                { RoutedEvent = System.Windows.Controls.Primitives.Thumb.DragCompletedEvent });
            view.UpdateLayout();
        }
    }

    [STATestMethod]
    public void RowsReportExplicitAndInheritedVisibilityAndHiddenLayersKeepTheirFlash()
    {
        using var stand = new LayerStand();
        var red = new byte[] { 0, 0, 255, 255 };
        var clear = new byte[4];
        stand.Store.Import(stand.Project, stand.Png("base", red, red));
        var left = ProfessionalImageStore.LayersFor(stand.Store.ImportLayer(stand.Project, stand.Png("left", red, clear)))[0].Id;
        var right = ProfessionalImageStore.LayersFor(stand.Store.ImportLayer(stand.Project, stand.Png("right", clear, red)))[0].Id;
        var group = Guid.NewGuid().ToString("N");
        stand.Store.ChangeLayers(stand.Project, layers => ProfessionalImageLayerTree.Group(layers, Ids(left, right), group, "Pair"));
        var hidden = stand.Store.ChangeLayers(stand.Project, layers => ProfessionalImageLayerTree.SetVisibility(layers, Ids(group, right), false));
        var view = new ProfessionalImageView(key => key, store: stand.Store);
        var nodes = ScenarioNavigationTests.LogicalDescendants(view).ToArray();
        var list = nodes.OfType<ListBox>().Single(box => AutomationProperties.GetAutomationId(box) == "ProfessionalImage.LayerItems");
        var owner = new Window { Content = view, Width = 960, Height = 720, ShowInTaskbar = false };
        try
        {
            owner.Show();
            owner.UpdateLayout();
            var states = Enumerable.Range(0, list.Items.Count)
                .Select(index => (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index))
                .ToDictionary(row => AutomationProperties.GetName(row), row => AutomationProperties.GetHelpText(row));
            Assert.AreEqual("ProfessionalImage.LayerVisibleStatus", states["base.png"]);
            Assert.AreEqual("ProfessionalImage.LayerHiddenStatus", states["Pair"]);
            Assert.AreEqual("ProfessionalImage.LayerHiddenStatus", states["right.png"]);
            Assert.AreEqual("ProfessionalImage.LayerHiddenByGroupStatus", states["left.png"]);
            var flash = stand.Store.ReadLayerFlash(stand.Project, hidden, group, 4, 8, 12, default);
            Assert.IsNotNull(flash);
            CollectionAssert.AreEqual(new byte[] { 12, 8, 4, 255, 0, 0, 0, 0 }, PixelRow(flash));
            var leaf = stand.Store.ReadLayerFlash(stand.Project, hidden, right, 4, 8, 12, default);
            Assert.IsNotNull(leaf);
            CollectionAssert.AreEqual(new byte[] { 0, 0, 0, 0, 12, 8, 4, 255 }, PixelRow(leaf));
            var overlay = nodes.OfType<Image>().Single(image => AutomationProperties.GetAutomationId(image) == "ProfessionalImage.LayerFlash");
            var row = Enumerable.Range(0, list.Items.Count)
                .Select(index => (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(index))
                .Single(item => AutomationProperties.GetName(item) == "right.png");
            _ = owner.Dispatcher.BeginInvoke(new Action(() =>
            {
                RaiseClick(System.Windows.Input.Mouse.PreviewMouseDownEvent);
                RaiseClick(System.Windows.Input.Mouse.PreviewMouseUpEvent);
            }));
            Assert.IsTrue(WaitFor(() => overlay.Visibility == Visibility.Visible && overlay.Source is BitmapSource));
            Assert.IsTrue(WaitFor(() => overlay.Visibility == Visibility.Collapsed && overlay.Source is null));
            Assert.AreEqual(hidden.Id, stand.Store.Open(stand.Project.RootFolder, makeCurrent: false).CurrentVersionId);

            void RaiseClick(RoutedEvent kind) => row.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, System.Windows.Input.MouseButton.Left)
                { RoutedEvent = kind });

            static bool WaitFor(Func<bool> condition)
            {
                var loop = new System.Windows.Threading.DispatcherFrame();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(15) };
                timer.Tick += (_, _) =>
                {
                    if (condition() || clock.ElapsedMilliseconds > 2500) loop.Continue = false;
                };
                timer.Start();
                System.Windows.Threading.Dispatcher.PushFrame(loop);
                timer.Stop();
                return condition();
            }
        }
        finally { owner.Close(); }
    }

    [STATestMethod]
    public void LayerPanelGroupsMultipleRowsAndMakesTheGroupExpandable()
    {
        using var stand = new LayerStand();
        var red = new byte[] { 0, 0, 255, 255 };
        var green = new byte[] { 0, 255, 0, 255 };
        stand.Store.Import(stand.Project, stand.Png("base", red, red));
        stand.Store.ImportLayer(stand.Project, stand.Png("layer", green, green));
        var view = new ProfessionalImageView(key => key, store: stand.Store);
        var nodes = ScenarioNavigationTests.LogicalDescendants(view).ToArray();
        var toggle = nodes.OfType<CheckBox>().Single(box => Id(box) == "WithoutBackground");
        Assert.IsTrue(toggle.IsEnabled);
        Assert.IsFalse(toggle.IsChecked == true);
        var list = nodes.OfType<ListBox>().Single(box => Id(box) == "LayerItems");
        var group = nodes.OfType<Button>().Single(button => Id(button) == "LayerGroupCommand");
        var ungroup = nodes.OfType<Button>().Single(button => Id(button) == "LayerUngroup");
        Assert.AreEqual(SelectionMode.Extended, list.SelectionMode);
        Assert.HasCount(2, list.Items);
        list.SelectAll();
        Assert.IsTrue(group.IsEnabled);
        group.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.HasCount(3, list.Items);
        Assert.IsTrue(ungroup.IsEnabled);
        ungroup.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.HasCount(2, list.Items);
        Assert.IsTrue(list.AllowDrop);

        static string Id(DependencyObject element) => AutomationProperties.GetAutomationId(element).Replace("ProfessionalImage.", "");
    }

    private static HashSet<string> Ids(params string[] ids) => ids.ToHashSet(StringComparer.Ordinal);

    private static byte[] PixelRow(BitmapSource bitmap, int row = 0)
    {
        var pixels = new byte[8];
        var source = new FormatConvertedBitmap(bitmap, PixelFormats.Bgra32, null, 0);
        source.CopyPixels(new Int32Rect(0, row, 2, 1), pixels, 8, 0);
        return pixels;
    }

    private sealed class LayerStand : IDisposable
    {
        private readonly DirectoryInfo _temp = Directory.CreateTempSubdirectory("LOPATA-Pro-Layers-");
        internal string Folder => _temp.FullName;
        internal ProfessionalImageStore Store { get; }
        internal ProfessionalImageProject Project { get; }
        internal ProfessionalImageProvenance Provenance { get; }

        internal LayerStand()
        {
            Store = new(Path.Combine(Folder, "projects"));
            Project = Store.Create("Layers", ProfessionalImageExecutor.Profiles[0]);
            Provenance = new("Generate", Project.ModelId, "test", "Draw a leaf");
        }

        internal string Png(string name, byte[] left, byte[] right)
        {
            var path = Path.Combine(Folder, name + ".png");
            var encoder = new PngBitmapEncoder();
            byte[] pixels = [.. left, .. right, .. left, .. right];
            encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(2, 2, 96, 96, PixelFormats.Bgra32, null,
                pixels, 8)));
            using var stream = File.Create(path);
            encoder.Save(stream);
            return path;
        }

        public void Dispose() => _temp.Delete(recursive: true);
    }
}
