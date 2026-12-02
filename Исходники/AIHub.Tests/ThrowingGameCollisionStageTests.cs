using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameCollisionStageTests
{
    [STATestMethod]
    public void SideRouteOpensWithoutHeightAnalysisAndSavesSeparateDepths()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var store = new ThrowingGameProjects();
            var layout = new ThrowingGameLayout(ViewX: .25, ViewY: .25, ViewWidth: .5, ViewHeight: .5);
            var game = CreateScene(files.File("source.png"), ThrowingGamePerspective.Side, store, layout);
            var page = SidePage(store, game);
            var control = Find<ThrowingGameSideCollisionControl>(page, "ThrowingGames.SideCollision.Workspace")!;
            Assert.AreEqual(64, control.GetSnapshot().Width);
            Assert.AreEqual(64, control.GetSnapshot().Height);

            Advance(page);
            PumpUntil(() => Find<ThrowingGameSideSceneAssemblyControl>(page)?.IsEnabled == true);
            StringAssert.Contains(Find<TextBlock>(page, "ThrowingGames.SideAssembly.Status")!.Text,
                "ThrowingGames.SideAssembly.GroundMissing");
            Assert.IsFalse(Find<Button>(page, "ThrowingGames.Project.StageNext")!.IsEnabled);
            Assert.IsTrue(page.TryHandleBack());
            PumpUntil(() => Find<ThrowingGameSideCollisionControl>(page)?.IsEnabled == true);

            var ground = new ThrowingGameSideGround(.10, .78, .93, .78);
            control.SetGround(ground);
            Find<TextBox>(control, "ThrowingGames.SideCollision.ForegroundDistance")!.Text = "7";
            Find<TextBox>(control, "ThrowingGames.SideCollision.BackgroundDistance")!.Text = "12";

            Assert.IsTrue(page.TryHandleBack());
            Advance(page);
            PumpUntil(() => Find<ThrowingGameSideCollisionControl>(page, "ThrowingGames.SideCollision.Workspace") is not null);
            Assert.AreSame(control, Find<ThrowingGameSideCollisionControl>(page, "ThrowingGames.SideCollision.Workspace"));
            Advance(page);
            PumpUntil(() => Find<ThrowingGameSideSceneAssemblyControl>(page, "ThrowingGames.SideAssembly.Workspace")?.IsEnabled == true);
            var assemblyStatus = Find<TextBlock>(page, "ThrowingGames.SideAssembly.Status")!.Text;
            StringAssert.Contains(assemblyStatus, "ThrowingGames.SideAssembly.NoDepth");
            StringAssert.Contains(assemblyStatus, "ThrowingGames.SideAssembly.GroundManual");
            var originalLayout = store.Load(game.Id).WorldLayout;
            var assembly = Find<ThrowingGameSideSceneAssemblyControl>(page, "ThrowingGames.SideAssembly.Workspace")!;
            Click(Find<Button>(assembly, "ThrowingGames.SideAssembly.Placement")!);
            Find<ComboBox>(assembly, "ThrowingGames.SideAssembly.PlacementGap")!.SelectedIndex = 2;
            Find<Slider>(assembly, "ThrowingGames.SideAssembly.PlacementDepth")!.Value = 40;
            Assert.IsTrue(assembly.TryPlaceObject(.42, .20));
            Find<CheckBox>(assembly, "ThrowingGames.SideAssembly.FloorEdges")!.IsChecked = true;
            var placement = new ThrowingGameSideObjectPlacement(Shovel: new(.42, .78), ShovelDepth: -.40);
            Click(Find<Button>(page, "ThrowingGames.Project.Save")!);
            PumpUntil(() => Find<TextBlock>(page, "ThrowingGames.Project.Status")!.Text == "ThrowingGames.Project.WorldSaved");

            var reopened = SidePage(store, store.Load(game.Id));
            var settings = Find<ThrowingGameSideCollisionControl>(reopened, "ThrowingGames.SideCollision.Workspace")!.GetSnapshot().Settings;
            Assert.AreEqual(new ThrowingGameSideCollisionSettings(7, 12, ground, placement, CloseFloorEdges: true), settings);
            Assert.AreEqual(originalLayout, store.Load(game.Id).WorldLayout);

            store.RememberEditorStep(store.Load(game.Id), new("Cannon", ThrowingGamePerspective.Side));
            var fallbackPage = CreatePage(store, store.Load(game.Id));
            var fallback = fallbackPage.RestoreEditorStepAsync();
            PumpUntil(() => fallback.IsCompleted);
            Assert.IsNotNull(Find<ThrowingGameObjectZonesControl>(fallbackPage));
            Assert.IsFalse(Find<Button>(fallbackPage, "ThrowingGames.Project.StageNext")!.IsEnabled);

            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameSideSceneAssemblyControl>(reopened)?.IsEnabled == true);
            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameObjectZonesControl>(reopened)?.IsEnabled == true);
            var zones = Find<ThrowingGameObjectZonesControl>(reopened)!;
            Assert.IsTrue(zones.TryPickPoint(new(.1, .2)));
            Assert.IsTrue(zones.TryPickPoint(new(.4, .45)));
            Find<ComboBox>(zones, "ThrowingGames.ObjectZones.Purpose")!.SelectedIndex = (int)ThrowingGameZonePurpose.EnemyMovement;
            Assert.IsTrue(zones.TryPickPoint(new(.6, .2)));
            Assert.IsTrue(zones.TryPickPoint(new(.9, .45)));
            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameCalibrationControl>(reopened)?.IsEnabled == true);
            Advance(reopened);
            Assert.IsNotNull(Find<ThrowingGameProjectileControl>(reopened));
            Assert.IsNull(Find<ThrowingGameLauncherControl>(reopened));
            Assert.AreEqual("ThrowingGames.Cannon.Open", Find<Button>(reopened, "ThrowingGames.Project.StageNext")!.Content);
            Advance(reopened);
            var cannon = Find<ThrowingGameCannonControl>(reopened)!;
            Assert.IsNotNull(cannon);
            Assert.AreEqual(.42, cannon.Settings.X, 1e-10);
            Assert.AreEqual(-.4, cannon.Settings.Depth, 1e-10);
            Assert.AreEqual(ThrowingGameCannonStyle.BlackClassic, cannon.Settings.Style);
            var finish = Find<ComboBox>(cannon, "ThrowingGames.Cannon.Style")!;
            Assert.HasCount(2, finish.Items);
            finish.SelectedIndex = 1;
            Assert.AreEqual(ThrowingGameCannonStyle.Gold, cannon.Settings.Style);
            Find<Slider>(cannon, "ThrowingGames.Cannon.Angle.Slider")!.Value = 33;
            Find<Slider>(cannon, "ThrowingGames.Cannon.Power.Slider")!.Value = 68;
            Click(Find<Button>(cannon, "ThrowingGames.Cannon.Fire")!);
            PumpUntil(() => cannon.Trial is not null);
            Assert.IsTrue(cannon.Trial!.Samples.Length > 2);
            Click(Find<Button>(cannon, "ThrowingGames.Cannon.Stop")!);
            Click(Find<Button>(reopened, "ThrowingGames.Project.Save")!);
            PumpUntil(() => Find<TextBlock>(reopened, "ThrowingGames.Project.Status")!.Text == "ThrowingGames.Project.WorldSaved");
            var savedGame = store.Load(game.Id);
            Assert.AreEqual(cannon.Settings, ThrowingGameProjects.ReadCannon(savedGame));
            Assert.AreEqual(new ThrowingGameEditorStep("Cannon", ThrowingGamePerspective.Side), store.ReadEditorStep(savedGame));
            var manifest = Directory.GetFiles(Path.GetDirectoryName(files.File("profile"))!, "*.LOPATAGUN", SearchOption.AllDirectories).Single();
            var bytes = File.ReadAllBytes(manifest);
            var resumePage = CreatePage(store, savedGame);
            var resume = resumePage.RestoreEditorStepAsync();
            PumpUntil(() => resume.IsCompleted);
            Assert.AreEqual(cannon.Settings, Find<ThrowingGameCannonControl>(resumePage)!.Settings);
            CollectionAssert.AreEqual(bytes, File.ReadAllBytes(manifest));

            Assert.AreEqual("ThrowingGames.RoundTarget.Title", Find<Button>(resumePage, "ThrowingGames.Project.StageNext")!.Content);
            Advance(resumePage);
            PumpUntil(() => Find<Button>(resumePage, "ThrowingGames.RoundTarget.Place")?.IsEnabled == true);
            var target = Find<ThrowingGameRoundTargetControl>(resumePage)!;
            Assert.IsNotNull(Find<ThrowingGameSideSceneViewport>(target, "ThrowingGames.RoundTarget.Viewport"));
            Find<Slider>(target, "ThrowingGames.RoundTarget.Softness.Slider")!.Value = 66;
            Click(Find<Button>(target, "ThrowingGames.RoundTarget.Place")!);
            PumpUntil(() => target.Settings.Placed && Find<Button>(target, "ThrowingGames.RoundTarget.Trial")!.IsEnabled);
            Assert.AreEqual("ThrowingGames.Parts.Title", Find<Button>(resumePage, "ThrowingGames.Project.StageNext")!.Content);
            Advance(resumePage);
            var parts = Find<ThrowingGamePartEditor>(resumePage)!;
            Click(Find<Button>(parts, "ThrowingGames.Parts.AddPart")!);
            Find<TextBox>(parts, "ThrowingGames.Parts.PartName")!.Text = "Боковая планка";
            Find<TextBox>(parts, "ThrowingGames.Parts.Mass")!.Text = "3";
            Assert.AreEqual("ThrowingGames.IntegratedStand.Open", Find<Button>(resumePage, "ThrowingGames.Project.StageNext")!.Content);
            Advance(resumePage);
            var stand = Find<ThrowingGameStandControl>(resumePage, "ThrowingGames.IntegratedStand.Workspace")!;
            Assert.IsTrue(stand.IsSide);
            Assert.IsNotNull(Find<ThrowingGameSideSceneViewport>(stand, "ThrowingGames.IntegratedStand.Viewport"));
            var catalog = Find<ComboBox>(stand, "ThrowingGames.IntegratedStand.Catalog")!;
            Assert.AreEqual("Боковая планка", ((ThrowingGamePart)catalog.SelectedItem).Name);
            Click(Find<Button>(stand, "ThrowingGames.IntegratedStand.Add")!);
            Assert.IsFalse(stand.TryPickTerrain(.01, .5));
            Assert.IsTrue(stand.TryPickTerrain(.67, .72));
            var placed = stand.Placements.Single();
            Assert.AreEqual("ThrowingGames.Camera.Open", Find<Button>(resumePage, "ThrowingGames.Project.StageNext")!.Content);
            Click(Find<Button>(stand, "ThrowingGames.IntegratedStand.ThrowAtPart")!);
            PumpUntil(() => stand.LastTrial is not null);
            Assert.AreEqual(0, stand.LastAim);
            Assert.IsTrue(stand.LastTrial!.CannonPower <= cannon.Settings.Power);
            Click(Find<Button>(stand, "ThrowingGames.IntegratedStand.Stop")!);
            Advance(resumePage);
            var cameraEditor = Find<ThrowingGameCameraControl>(resumePage)!;
            var aim = Find<ComboBox>(cameraEditor, "ThrowingGames.Camera.Aim")!;
            Assert.HasCount(2, aim.Items);
            Assert.AreEqual(1, aim.SelectedIndex);
            aim.SelectedIndex = 0;
            aim.SelectedIndex = 1;
            PumpUntil(() => ReferenceEquals(cameraEditor.Trial, stand.LastTrial));
            Assert.AreEqual(placed.Id, cameraEditor.Settings.AimId);
            cameraEditor.Measure(new Size(1400, 770));
            cameraEditor.Arrange(new Rect(0, 0, 1400, 770));
            cameraEditor.UpdateLayout();
            var cameraViewport = Find<ThrowingGameSideSceneViewport>(cameraEditor)!;
            PumpUntil(() => cameraViewport.HasSceneTextures);
            foreach (var (phase, key) in new[] { ("Release", Key.W), ("Flight", Key.Right), ("Landing", Key.E) })
            {
                Click(Find<Button>(cameraEditor, $"ThrowingGames.Camera.{phase}")!);
                Assert.IsTrue(cameraViewport.MoveCamera(key, fast: false));
                Click(Find<Button>(cameraEditor, $"ThrowingGames.Camera.{phase}.Fix")!);
                Assert.AreEqual("✓", Find<TextBlock>(cameraEditor, $"ThrowingGames.Camera.{phase}.State")!.Text);
                Assert.IsInstanceOfType<BitmapSource>(Find<Image>(cameraEditor, $"ThrowingGames.Camera.{phase}.Snapshot")!.Source);
            }
            Assert.AreNotEqual(cameraEditor.Settings.Thumbnails!.Release, cameraEditor.Settings.Thumbnails.Flight);
            Assert.AreNotEqual(cameraEditor.Settings.Thumbnails.Flight, cameraEditor.Settings.Thumbnails.Landing);
            Find<Slider>(cameraEditor, "ThrowingGames.Camera.SpeedSlider")!.Value = 75;
            var cameraSettings = cameraEditor.Settings;
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Play")!);
            Assert.IsTrue(Find<Button>(cameraEditor, "ThrowingGames.Camera.Stop")!.IsEnabled);
            Assert.IsFalse(cameraViewport.MoveCamera(Key.W, fast: false));
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Stop")!);
            Assert.AreEqual(cameraSettings, cameraEditor.Settings);
            Click(Find<Button>(resumePage, "ThrowingGames.Project.Save")!);
            PumpUntil(() => Find<TextBlock>(resumePage, "ThrowingGames.Project.Status")!.Text == "ThrowingGames.Project.WorldSaved");
            var withTargetAndParts = store.Load(game.Id);
            Assert.IsTrue(ThrowingGameProjects.ReadRoundTarget(withTargetAndParts).Placed);
            Assert.AreEqual(66, ThrowingGameProjects.ReadRoundTarget(withTargetAndParts).CenterSoftness);
            Assert.AreEqual("Боковая планка", ThrowingGameProjects.ReadParts(withTargetAndParts).Single().Name);
            Assert.AreEqual(cannon.Settings, ThrowingGameProjects.ReadCannon(withTargetAndParts));
            Assert.AreEqual(placed, ThrowingGameProjects.ReadStandPlacements(withTargetAndParts, side: true).Single());
            Assert.IsEmpty(ThrowingGameProjects.ReadStandPlacements(withTargetAndParts));
            Assert.AreEqual(cameraSettings, ThrowingGameProjects.ReadCamera(withTargetAndParts, side: true));
            Assert.IsNull(ThrowingGameProjects.ReadCamera(withTargetAndParts));
            Assert.AreEqual(new ThrowingGameEditorStep("Camera", ThrowingGamePerspective.Side), store.ReadEditorStep(withTargetAndParts));
            var partsPage = CreatePage(store, withTargetAndParts);
            var restoreParts = partsPage.RestoreEditorStepAsync();
            PumpUntil(() => restoreParts.IsCompleted);
            var reopenedCamera = Find<ThrowingGameCameraControl>(partsPage)!;
            Assert.AreEqual(cameraSettings, reopenedCamera.Settings);
            Assert.IsInstanceOfType<BitmapSource>(Find<Image>(reopenedCamera, "ThrowingGames.Camera.Landing.Snapshot")!.Source);
            Assert.IsTrue(partsPage.TryHandleBack());
            Assert.AreEqual(placed, Find<ThrowingGameStandControl>(partsPage)!.Placements.Single());
            Assert.IsTrue(partsPage.TryHandleBack());
            Assert.AreEqual("Боковая планка", Find<ThrowingGamePartEditor>(partsPage)!.Parts.Single().Name);

            const string hub = "ThrowingGames.ProjectHub.";
            Assert.AreEqual(hub + "Audio", Find<Button>(resumePage, "ThrowingGames.Project.StageNext")!.Content);
            Advance(resumePage);
            Assert.IsNotNull(Find<UserControl>(resumePage, hub + "AudioWorkspace"));
            AssertAudioRows(resumePage, "Cannon");
            Assert.IsNotNull(Find<Button>(resumePage, hub + "Step.Cannon"));
            Assert.IsNull(Find<Button>(resumePage, hub + "Step.Launcher"));
            Assert.IsTrue(Find<Button>(resumePage, hub + "Step.StartScreen")!.IsEnabled);
            Assert.IsTrue(Find<Button>(resumePage, hub + "Launch")!.IsEnabled);
            Advance(resumePage);
            Assert.IsNotNull(Find<ThrowingGameStartEditor>(resumePage));
            Advance(resumePage);
            Assert.IsNotNull(Find<ThrowingGameExportControl>(resumePage));
            Click(Find<Button>(resumePage, hub + "Step.Audio")!);
            Click(Find<Button>(resumePage, hub + "Export")!);
            Assert.IsNotNull(Find<ThrowingGameExportControl>(resumePage));
            Click(Find<Button>(resumePage, hub + "Step.Audio")!);

            Assert.AreEqual(new ThrowingGameEditorStep("Audio", ThrowingGamePerspective.Side, HubUnlocked: true),
                store.ReadEditorStep(withTargetAndParts));
            var reopenedHub = CreatePage(store, withTargetAndParts);
            var restoreHub = reopenedHub.RestoreEditorStepAsync();
            PumpUntil(() => restoreHub.IsCompleted);
            Assert.IsNotNull(Find<UserControl>(reopenedHub, hub + "AudioWorkspace"));
            Click(Find<Button>(reopenedHub, hub + "Overview")!);
            Assert.IsNotNull(Find<UserControl>(reopenedHub, hub + "OverviewWorkspace"));
            foreach (var (background, foreground) in new[] { ("#111827", "#F8FAFC"), ("#F8F8F8", "#1F1F1F"), ("#111827", "#F8FAFC") })
            {
                var buttonBackground = (Color)ColorConverter.ConvertFromString(background);
                var buttonForeground = (Color)ColorConverter.ConvertFromString(foreground);
                reopenedHub.Resources["SecondaryButtonBackgroundBrush"] = new SolidColorBrush(buttonBackground);
                reopenedHub.Resources["TextPrimaryBrush"] = new SolidColorBrush(buttonForeground);
                foreach (var key in new[] { "Launch", "Export", "Step.Cannon", "Step.StartScreen", "Overview", "Edit.Parts" })
                {
                    var button = Find<Button>(reopenedHub, hub + key)!;
                    button.ApplyTemplate();
                    var frame = button.Template.FindName("Frame", button) as Border;
                    Assert.IsNotNull(frame, key);
                    Assert.AreEqual(buttonBackground, ((SolidColorBrush)frame.Background).Color, key);
                    Assert.AreEqual(buttonForeground, ((SolidColorBrush)button.Foreground).Color, key);
                }
            }
            Click(Find<Button>(reopenedHub, hub + "Edit.Parts")!);
            PumpUntil(() => Find<Button>(reopenedHub, hub + "Step.Audio")!.IsEnabled);
            Assert.AreEqual("Боковая планка", Find<ThrowingGamePartEditor>(reopenedHub)!.Parts.Single().Name);
            Click(Find<Button>(reopenedHub, hub + "Step.World")!);
            Assert.AreEqual(new ThrowingGameEditorStep("World", ThrowingGamePerspective.Side, HubUnlocked: true),
                store.ReadEditorStep(withTargetAndParts));

            var reopenedWorld = CreatePage(store, withTargetAndParts);
            var restoreWorld = reopenedWorld.RestoreEditorStepAsync();
            PumpUntil(() => restoreWorld.IsCompleted);
            Assert.IsNull(Find<UserControl>(reopenedWorld, hub + "AudioWorkspace"));
            Click(Find<Button>(reopenedWorld, hub + "Step.Audio")!);
            Assert.IsNotNull(Find<UserControl>(reopenedWorld, hub + "AudioWorkspace"));
            AssertStartScreenStep(store, withTargetAndParts, reopenedWorld, ThrowingGamePerspective.Side);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [STATestMethod]
    public void TopRouteBuildsFromTheTerrainResultShownInTheEditor()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            var store = new ThrowingGameProjects();
            var layout = new ThrowingGameLayout();
            var game = CreateScene(files.File("source.png"), ThrowingGamePerspective.Top, store, layout);
            var source = store.GetWorldImagePath(game)!;
            var folder = Path.Combine(store.TerrainDirectory(game.Id), new string('a', 64), new string('b', 64));
            Directory.CreateDirectory(folder);
            var height = Path.Combine(folder, "height.png");
            var distance = Path.Combine(folder, "distance.png");
            File.Copy(source, height);
            File.Copy(source, distance);
            using (var archive = ZipFile.Open(Path.Combine(folder, "geometry.npz"), ZipArchiveMode.Create))
            {
                WriteArray(archive, "source_size", "<i8", "(2,)", writer => WriteInts(writer, 128, 128));
                WriteArray(archive, "native_crop", "<i8", "(4,)", writer => WriteInts(writer, 0, 0, 128, 128));
                WriteArray(archive, "model_size", "<i8", "(2,)", writer => WriteInts(writer, 4, 4));
                WriteArray(archive, "model_crop", "<i8", "(4,)", writer => WriteInts(writer, 0, 0, 4, 4));
                WriteArray(archive, "height", "<f4", "(4, 4)", writer =>
                {
                    for (var index = 0; index < 16; index++) writer.Write(.2f);
                });
            }
            var camera = new ThrowingGameTerrainCamera(ThrowingGamePerspective.Top, 90);
            var summary = new ThrowingGameTerrainSummary(128, 128, 128, 128, [0, 0, 128, 128], false, new double?[141], new double?[141],
                .5, .02, 0, [new(.12, false, .01, null), new(.4, false, .08, null)], 90, .005, false, false);
            var result = new ThrowingGameTerrainResult(game.Id, source, layout, camera, null, height, distance, summary, null);
            var page = CreatePage(store, game);

            var viewing = page.ViewTerrainAsync(result);
            PumpUntil(() => viewing.IsCompleted);
            Assert.IsTrue(viewing.GetAwaiter().GetResult());
            Assert.IsTrue(ScenarioNavigationTests.LogicalDescendants(page).OfType<TextBlock>()
                .Any(text => text.Text == "ThrowingGames.Terrain.Contact"), "The terrain step must use the mesh trial instead of the stored clear result.");
            Advance(page);
            PumpUntil(() => Find<ThrowingGameTopCollisionControl>(page) is not null);
            var control = Find<ThrowingGameTopCollisionControl>(page)!;
            PumpUntil(() => control.WhenReady.IsCompleted);
            var mesh = control.CurrentMesh;
            Assert.IsNotNull(mesh, "The collision surface must build from the visible terrain result.");
            Assert.AreEqual(18, mesh.TriangleCount);
            Assert.IsTrue(mesh.TryGetHeight(0, 0, out var sample));
            Assert.AreEqual(.2, sample, 1e-6);

            Find<Slider>(control, "ThrowingGames.Collision.Top.HeightFactor")!.Value = 1.5;
            PumpUntil(() => control.WhenReady.IsCompleted);
            Assert.AreEqual(.3, control.CurrentMesh!.MaxHeight, 1e-6);
            Find<ComboBox>(control, "ThrowingGames.Collision.Top.Density")!.SelectedValue =
                ThrowingGameTopCollisionSettings.OriginalDensity;
            PumpUntil(() => control.WhenReady.IsCompleted);
            Click(Find<Button>(page, "ThrowingGames.Project.Save")!);
            PumpUntil(() => Find<TextBlock>(page, "ThrowingGames.Project.Status")!.Text == "ThrowingGames.Project.WorldSaved");
            var scene = store.GetCollisionSceneAsync(game, default);
            PumpUntil(() => scene.IsCompleted);
            var saved = store.LoadTopCollisionAsync(scene.GetAwaiter().GetResult(), result, default);
            PumpUntil(() => saved.IsCompleted);
            Assert.AreEqual(new ThrowingGameTopCollisionSettings(1.5, ThrowingGameTopCollisionSettings.OriginalDensity),
                saved.GetAwaiter().GetResult());

            Advance(page);
            PumpUntil(() => Find<ThrowingGameCalibrationControl>(page)?.IsEnabled == true);
            var setup = Find<ThrowingGameCalibrationControl>(page)!;
            var tabs = Find<TabControl>(setup, "ThrowingGames.Calibration.Tabs")!;
            var mannequin = Find<TabItem>(setup, "ThrowingGames.Calibration.MannequinTab")!;
            var stand = Find<TabItem>(setup, "ThrowingGames.Calibration.StandTab")!;
            Assert.AreEqual(Visibility.Collapsed, stand.Visibility);
            tabs.SelectedItem = mannequin;

            Advance(page);
            PumpUntil(() => Find<ThrowingGameObjectZonesControl>(page)?.IsEnabled == true);
            var zoneEditor = Find<ThrowingGameObjectZonesControl>(page)!;
            var next = Find<Button>(page, "ThrowingGames.Project.StageNext")!;
            Assert.IsFalse(next.IsEnabled);
            Assert.IsTrue(zoneEditor.TryPickPoint(new(.1, .53)));
            Assert.IsTrue(zoneEditor.TryPickPoint(new(.47, .81)));
            Assert.IsFalse(next.IsEnabled);
            Find<ComboBox>(zoneEditor, "ThrowingGames.ObjectZones.Purpose")!.SelectedIndex = (int)ThrowingGameZonePurpose.EnemyMovement;
            Assert.IsTrue(zoneEditor.TryPickPoint(new(.6, .2)));
            Assert.IsTrue(zoneEditor.TryPickPoint(new(.8, .45)));
            Assert.IsTrue(next.IsEnabled);

            Find<ComboBox>(zoneEditor, "ThrowingGames.ObjectZones.Shape")!.SelectedIndex = (int)ThrowingGameZoneShape.Polygon;
            Assert.IsTrue(zoneEditor.TryPickPoint(new(.65, .25)));
            Assert.IsFalse(next.IsEnabled);
            Click(Find<Button>(zoneEditor, "ThrowingGames.ObjectZones.CancelContour")!);
            Advance(page);
            PumpUntil(() => Find<ThrowingGameCalibrationControl>(page)?.IsEnabled == true);
            Assert.AreSame(setup, Find<ThrowingGameCalibrationControl>(page));
            Assert.AreSame(stand, tabs.SelectedItem);
            Assert.AreEqual(Visibility.Collapsed, mannequin.Visibility);

            Advance(page);
            var projectile = Find<ThrowingGameProjectileControl>(page);
            Assert.IsNotNull(projectile);
            Advance(page);
            PumpUntil(() => Find<ThrowingGameLauncherControl>(page)?.IsEnabled == true);
            var launcher = Find<ThrowingGameLauncherControl>(page)!;
            Assert.AreEqual(new ThrowingGameLauncherSettings(), launcher.Settings);
            Assert.IsTrue(Find<Button>(page, "ThrowingGames.Project.StageNext")!.IsEnabled);
            Click(Find<Button>(launcher, "ThrowingGames.Launcher.Stand")!);
            Assert.AreEqual("ThrowingGames.Launcher.StandReady", Find<TextBlock>(launcher, "ThrowingGames.Launcher.Status")!.Text);
            Assert.IsTrue(Find<Button>(launcher, "ThrowingGames.Launcher.Maximum")!.IsEnabled);
            Find<Slider>(launcher, "ThrowingGames.Launcher.Force.Slider")!.Value = 47.5;
            Find<Slider>(launcher, "ThrowingGames.Launcher.Boost.Slider")!.Value = 17.5;
            var launcherSettings = new ThrowingGameLauncherSettings(47.5, 17.5);
            Assert.AreEqual(launcherSettings, launcher.Settings);
            Advance(page);
            PumpUntil(() => Find<ThrowingGameRoundTargetControl>(page)?.IsEnabled == true);
            var roundTarget = Find<ThrowingGameRoundTargetControl>(page)!;
            Assert.AreEqual(new ThrowingGameRoundTargetSettings(), roundTarget.Settings);
            Advance(page);
            var parts = Find<ThrowingGamePartEditor>(page)!;
            Assert.IsNotNull(parts);
            Assert.IsEmpty(parts.Parts);
            Assert.AreEqual("ThrowingGames.IntegratedStand.Open", Find<Button>(page, "ThrowingGames.Project.StageNext")!.Content);
            Click(Find<Button>(parts, "ThrowingGames.Parts.AddPart")!);
            foreach (var field in new[] { "Mass", "PartSoftness", "SizeX", "SizeY", "SizeZ", "PositionX", "PositionY", "PositionZ",
                         "RotationX", "RotationY", "RotationZ", "ShapeSoftness" })
                Assert.IsNotNull(Find<Slider>(parts, $"ThrowingGames.Parts.{field}.Slider"));
            Find<TextBox>(parts, "ThrowingGames.Parts.PartName")!.Text = "Планка";
            var mass = Find<TextBox>(parts, "ThrowingGames.Parts.Mass")!;
            var save = Find<Button>(page, "ThrowingGames.Project.Save")!;
            mass.Text = "ошибка";
            Assert.IsFalse(save.IsEnabled);
            mass.Text = "3";
            Assert.IsTrue(save.IsEnabled);
            Find<TextBox>(parts, "ThrowingGames.Parts.PartSoftness")!.Text = "65";
            var texturePath = files.File("source.png");
            Assert.IsTrue(parts.TryLoadTexture(texturePath));
            var textureName = ThrowingGameProjects.InspectPartTexture(texturePath);
            Find<ComboBox>(parts, "ThrowingGames.Parts.TextureMode")!.SelectedIndex = 1;
            Find<ComboBox>(parts, "ThrowingGames.Parts.Shape")!.SelectedIndex = (int)ThrowingGamePartShape.Cylinder;
            Click(Find<Button>(parts, "ThrowingGames.Parts.AddShape")!);
            var positionX = Find<TextBox>(parts, "ThrowingGames.Parts.PositionX")!;
            positionX.Text = "20";
            Assert.IsFalse(save.IsEnabled);
            Click(Find<Button>(parts, "ThrowingGames.Parts.FitToLimit")!);
            Assert.IsTrue(save.IsEnabled);
            Find<TextBox>(parts, "ThrowingGames.Parts.SizeY")!.Text = "1";
            positionX.Text = "2";
            var rotationZ = Find<Slider>(parts, "ThrowingGames.Parts.RotationZ.Slider")!;
            rotationZ.Value = 45;
            Assert.AreEqual("45", Find<TextBox>(parts, "ThrowingGames.Parts.RotationZ")!.Text);
            var overrideSoftness = Find<CheckBox>(parts, "ThrowingGames.Parts.CustomSoftness")!;
            overrideSoftness.IsChecked = true;
            Find<TextBox>(parts, "ThrowingGames.Parts.ShapeSoftness")!.Text = "20";
            Advance(page);
            var integratedStand = Find<ThrowingGameStandControl>(page)!;
            Assert.IsNotNull(integratedStand);
            Assert.IsTrue(Find<Button>(integratedStand, "ThrowingGames.IntegratedStand.Trial")!.IsEnabled);
            var add = Find<Button>(integratedStand, "ThrowingGames.IntegratedStand.Add")!;
            Assert.IsTrue(add.IsEnabled, "The stand must see the unsaved part definition.");
            Click(add);
            Assert.IsTrue(integratedStand.TryPickTerrain(.45, .55));
            var placed = integratedStand.Placements.Single();
            Assert.AreEqual(parts.Parts.Single().Id, placed.PartId);
            Assert.AreEqual(.45, placed.U);
            Assert.AreEqual(.55, placed.V);
            Assert.IsTrue(Find<Button>(integratedStand, "ThrowingGames.IntegratedStand.ThrowAtPart")!.IsEnabled);
            Assert.AreEqual("ThrowingGames.Camera.Open", Find<Button>(page, "ThrowingGames.Project.StageNext")!.Content);
            Advance(page);
            var cameraEditor = Find<ThrowingGameCameraControl>(page)!;
            Assert.IsNotNull(cameraEditor);
            var cameraAim = Find<ComboBox>(cameraEditor, "ThrowingGames.Camera.Aim")!;
            Assert.HasCount(2, cameraAim.Items);
            cameraAim.SelectedIndex = 1;
            PumpUntil(() => cameraEditor.Trial is not null);
            Assert.AreEqual(placed.Id, cameraEditor.Settings.AimId);
            cameraEditor.Measure(new Size(1400, 770));
            cameraEditor.Arrange(new Rect(0, 0, 1400, 770));
            cameraEditor.UpdateLayout();
            var cameraViewport = Find<ThrowingGameLauncherViewport>(cameraEditor)!;
            Assert.IsTrue(cameraViewport.MoveCamera(Key.W, fast: false));
            Assert.IsNull(cameraEditor.Settings.Release);
            Assert.IsNull(Find<Image>(cameraEditor, "ThrowingGames.Camera.Release.Snapshot")!.Source);
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Release.Fix")!);
            var releasePose = cameraEditor.Settings.Release;
            Assert.IsNotNull(releasePose);
            var releaseThumbnail = cameraEditor.Settings.Thumbnails!.Release;
            Assert.IsNotNull(releaseThumbnail);
            Assert.AreEqual("✓", Find<TextBlock>(cameraEditor, "ThrowingGames.Camera.Release.State")!.Text);
            Assert.IsInstanceOfType<BitmapSource>(Find<Image>(cameraEditor, "ThrowingGames.Camera.Release.Snapshot")!.Source);
            Assert.IsTrue(cameraViewport.MoveCamera(Key.E, fast: false));
            Assert.AreEqual(releasePose, cameraEditor.Settings.Release);
            Assert.AreEqual("ThrowingGames.Camera.Edited", Find<TextBlock>(cameraEditor, "ThrowingGames.Camera.Release.State")!.Text);
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Release.Fix")!);
            releasePose = cameraEditor.Settings.Release;
            Assert.AreNotEqual(releaseThumbnail, cameraEditor.Settings.Thumbnails!.Release);
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Flight")!);
            Assert.IsTrue(cameraViewport.MoveCamera(Key.Right, fast: false));
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Flight.Fix")!);
            Assert.IsNotNull(cameraEditor.Settings.Flight);
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Landing")!);
            Assert.IsTrue(cameraViewport.MoveCamera(Key.E, fast: false));
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Landing.Fix")!);
            Assert.IsNotNull(cameraEditor.Settings.Landing);
            Assert.AreEqual(releasePose, cameraEditor.Settings.Release);
            Assert.AreNotEqual(cameraEditor.Settings.Thumbnails!.Flight, cameraEditor.Settings.Thumbnails.Landing);
            Find<Slider>(cameraEditor, "ThrowingGames.Camera.SpeedSlider")!.Value = 65;
            var cameraSettings = cameraEditor.Settings;
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Play")!);
            Assert.IsTrue(Find<Button>(cameraEditor, "ThrowingGames.Camera.Stop")!.IsEnabled);
            Assert.IsFalse(cameraViewport.MoveCamera(Key.W, fast: false));
            Click(Find<Button>(cameraEditor, "ThrowingGames.Camera.Stop")!);
            Assert.AreEqual(cameraSettings, cameraEditor.Settings);
            Click(save);
            PumpUntil(() => Find<TextBlock>(page, "ThrowingGames.Project.Status")!.Text == "ThrowingGames.Project.WorldSaved");
            var persisted = store.Load(game.Id);
            Assert.AreEqual(launcherSettings, ThrowingGameProjects.ReadLauncher(persisted));
            var savedPart = ThrowingGameProjects.ReadParts(persisted).Single();
            Assert.AreEqual(placed, ThrowingGameProjects.ReadStandPlacements(persisted).Single());
            Assert.AreEqual(cameraSettings, ThrowingGameProjects.ReadCamera(persisted));
            Assert.AreEqual("Планка", savedPart.Name);
            Assert.AreEqual(3d, savedPart.MassKg);
            Assert.AreEqual(65d, savedPart.Softness);
            Assert.HasCount(2, savedPart.Primitives);
            Assert.IsNull(savedPart.Primitives[0].Softness);
            Assert.AreEqual(textureName, savedPart.Primitives[0].TextureFile);
            Assert.IsTrue(savedPart.Primitives[0].TexturePerFace);
            Assert.IsTrue(File.Exists(store.ResolvePartTexture(persisted, textureName)));
            var cylinder = savedPart.Primitives[1];
            Assert.AreEqual(ThrowingGamePartShape.Cylinder, cylinder.Shape);
            Assert.AreEqual(1d, cylinder.SizeY);
            Assert.AreEqual(2d, cylinder.X);
            Assert.AreEqual(45d, cylinder.RotateZ);
            Assert.AreEqual(20d, cylinder.Softness ?? double.NaN);

            Assert.IsTrue(page.TryHandleBack());
            Assert.AreSame(integratedStand, Find<ThrowingGameStandControl>(page));
            Assert.IsTrue(page.TryHandleBack());
            Assert.AreSame(parts, Find<ThrowingGamePartEditor>(page));
            Assert.IsTrue(page.TryHandleBack());
            PumpUntil(() => Find<ThrowingGameRoundTargetControl>(page)?.IsEnabled == true);
            Advance(page);
            Assert.AreSame(parts, Find<ThrowingGamePartEditor>(page));
            Assert.IsTrue(page.TryHandleBack());
            PumpUntil(() => Find<ThrowingGameRoundTargetControl>(page)?.IsEnabled == true);
            Assert.IsTrue(page.TryHandleBack());
            PumpUntil(() => Find<ThrowingGameLauncherControl>(page)?.IsEnabled == true);
            Assert.AreSame(launcher, Find<ThrowingGameLauncherControl>(page));
            Assert.IsTrue(page.TryHandleBack());
            Assert.AreSame(projectile, Find<ThrowingGameProjectileControl>(page));
            Assert.IsTrue(page.TryHandleBack());
            PumpUntil(() => Find<ThrowingGameCalibrationControl>(page)?.IsEnabled == true);

            Assert.IsTrue(page.TryHandleBack());
            PumpUntil(() => Find<ThrowingGameObjectZonesControl>(page)?.IsEnabled == true);
            Assert.AreSame(zoneEditor, Find<ThrowingGameObjectZonesControl>(page));
            Assert.IsTrue(page.TryHandleBack());
            PumpUntil(() => Find<ThrowingGameCalibrationControl>(page)?.IsEnabled == true);
            Assert.AreSame(mannequin, tabs.SelectedItem);

            var reopened = CreatePage(store, persisted);
            var viewingSaved = reopened.ViewTerrainAsync(result);
            PumpUntil(() => viewingSaved.IsCompleted);
            Assert.IsTrue(viewingSaved.GetAwaiter().GetResult());
            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameTopCollisionControl>(reopened)?.WhenReady.IsCompleted == true);
            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameCalibrationControl>(reopened)?.HasTopSurface == true);
            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameObjectZonesControl>(reopened)?.CanAdvance == true);
            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameCalibrationControl>(reopened)?.IsEnabled == true);
            Advance(reopened);
            Assert.IsNotNull(Find<ThrowingGameProjectileControl>(reopened));
            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameLauncherControl>(reopened)?.IsEnabled == true);
            var reopenedLauncher = Find<ThrowingGameLauncherControl>(reopened)!;
            Assert.AreEqual(launcherSettings, reopenedLauncher.Settings);
            Assert.AreEqual(47.5, Find<Slider>(reopenedLauncher, "ThrowingGames.Launcher.Force.Slider")!.Value);
            Assert.AreEqual(17.5, Find<Slider>(reopenedLauncher, "ThrowingGames.Launcher.Boost.Slider")!.Value);
            Advance(reopened);
            PumpUntil(() => Find<ThrowingGameRoundTargetControl>(reopened)?.IsEnabled == true);
            Advance(reopened);
            var reopenedParts = Find<ThrowingGamePartEditor>(reopened)!;
            Assert.AreEqual(savedPart.Id, reopenedParts.Parts.Single().Id);
            CollectionAssert.AreEqual(savedPart.Primitives, reopenedParts.Parts.Single().Primitives);
            Assert.AreEqual("Планка", Find<TextBox>(reopenedParts, "ThrowingGames.Parts.PartName")!.Text);
            Assert.AreEqual(1, Find<ComboBox>(reopenedParts, "ThrowingGames.Parts.TextureMode")!.SelectedIndex);
            Advance(reopened);
            Assert.AreEqual(placed, Find<ThrowingGameStandControl>(reopened)!.Placements.Single());
            Advance(reopened);
            var reopenedCamera = Find<ThrowingGameCameraControl>(reopened)!;
            Assert.AreEqual(cameraSettings, reopenedCamera.Settings);
            Assert.AreEqual(1, Find<ComboBox>(reopenedCamera, "ThrowingGames.Camera.Aim")!.SelectedIndex);
            Assert.AreEqual(65d, Find<Slider>(reopenedCamera, "ThrowingGames.Camera.SpeedSlider")!.Value);
            foreach (var stage in new[] { "Release", "Flight", "Landing" })
            {
                Assert.IsInstanceOfType<BitmapSource>(Find<Image>(reopenedCamera, $"ThrowingGames.Camera.{stage}.Snapshot")!.Source);
                Assert.AreEqual("✓", Find<TextBlock>(reopenedCamera, $"ThrowingGames.Camera.{stage}.State")!.Text);
            }
            const string hub = "ThrowingGames.ProjectHub.";
            Assert.AreEqual(hub + "Audio", Find<Button>(reopened, "ThrowingGames.Project.StageNext")!.Content);
            Advance(reopened);
            Assert.IsNotNull(Find<UserControl>(reopened, hub + "AudioWorkspace"));
            AssertAudioRows(reopened, "Footsteps", "Throw");
            Assert.IsNotNull(Find<Button>(reopened, hub + "Step.Launcher"));
            Assert.IsNull(Find<Button>(reopened, hub + "Step.Cannon"));
            AssertStartScreenStep(store, store.Load(persisted.Id), reopened, ThrowingGamePerspective.Top);
            Click(Find<Button>(reopened, hub + "Step.Camera")!);
            PumpUntil(() => Find<Button>(reopened, hub + "Step.Audio")!.IsEnabled);
            Assert.AreEqual(cameraSettings, Find<ThrowingGameCameraControl>(reopened)!.Settings);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [TestMethod]
    public async Task AcceptedLayerInTheSavedProjectBecomesSolidInsteadOfACutout()
    {
        var directory = Environment.GetEnvironmentVariable("LOPATA_COLLISION_LIVE_TERRAIN");
        if (string.IsNullOrWhiteSpace(directory))
            Assert.Inconclusive("Set an existing terrain receipt directory for the saved project with an accepted layer.");
        using var receipt = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "terrain.json")));
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var id = receipt.RootElement.GetProperty("scene").GetProperty("projectId").GetString()!;
        var summary = receipt.RootElement.GetProperty("summary").Deserialize<ThrowingGameTerrainSummary>(options)!;
        var scale = receipt.RootElement.GetProperty("scale").Deserialize<ThrowingGameTerrainScale>(options);
        var store = new ThrowingGameProjects();
        var scene = await store.GetCollisionSceneAsync(store.Load(id), default);
        var terrain = new ThrowingGameTerrainResult(id, scene.SourcePath, scene.Layout, scene.Camera, scale,
            Path.Combine(directory, "height.png"), Path.Combine(directory, "distance.png"), summary, null);
        var map = ThrowingGameCollisionMesh.Read(terrain);
        Assert.IsGreaterThan(15_000, map.StitchedSamples);
        Assert.AreEqual((byte)2, map.Corrections[762 * map.Width + 621]);
        var mesh = map.Build(new(Density: 1024));
        var x = (621d / (map.Width - 1) - .5) * mesh.SpanX;
        var z = (762d / (map.Height - 1) - .5) * mesh.SpanZ;
        Assert.IsTrue(mesh.TryGetHeight(x, z, out var surface));
        Assert.IsGreaterThan(.005, surface);
    }

    [STATestMethod]
    public void GeneratedTextureWaitsForExplicitApplicationWhenTheSelectedShapeChanges()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var image = files.File("generated.png");
        var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr32, null, new byte[] { 70, 120, 200, 0 }, 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var output = File.Create(image)) encoder.Save(output);
        var editor = new ThrowingGamePartEditor(key => key,
            [new(Guid.NewGuid(), "Планка", 1, 50, [new(), new(ThrowingGamePartShape.Cylinder)])]);
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? submitted = null;
        editor.ConfigureTextureGenerator((prompt, _) => { submitted = prompt; return completion.Task; });
        var window = new Window { Content = editor, Width = 850, Height = 620, ShowInTaskbar = false, ShowActivated = false };
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            window.Show();
            PumpUntil(() => editor.IsLoaded);
            Find<TextBox>(editor, "ThrowingGames.Parts.TexturePrompt")!.Text = "Голубая эмаль";
            Click(Find<Button>(editor, "ThrowingGames.Parts.GenerateTexture")!);
            Assert.AreEqual("Голубая эмаль", submitted);
            var selection = Find<ListBox>(editor, "ThrowingGames.Parts.PrimitiveList")!;
            selection.SelectedIndex = 1;
            completion.SetResult(image);
            var apply = Find<Button>(editor, "ThrowingGames.Parts.ApplyGeneratedTexture")!;
            PumpUntil(() => apply.Visibility == Visibility.Visible);
            Assert.IsTrue(editor.Parts.Single().Primitives.All(primitive => primitive.TextureFile is null));
            selection.SelectedIndex = 0;
            Click(apply);
            var primitives = editor.Parts.Single().Primitives;
            Assert.AreEqual(ThrowingGameProjects.InspectPartTexture(image), primitives[0].TextureFile);
            Assert.IsNull(primitives[1].TextureFile);
            Assert.AreEqual(Visibility.Collapsed, apply.Visibility);
        }
        finally
        {
            window.Close();
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [STATestMethod]
    [TestCategory("LiveTerrainAssets")]
    public void TopEditorReadsTheExistingDetailedRoomArchive()
    {
        var directory = Environment.GetEnvironmentVariable("LOPATA_COLLISION_STAND_TERRAIN");
        var source = Environment.GetEnvironmentVariable("LOPATA_COLLISION_STAND_SOURCE");
        if (string.IsNullOrWhiteSpace(directory) || string.IsNullOrWhiteSpace(source))
            Assert.Inconclusive("Set the existing room terrain and source paths for the archive smoke test.");

        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            using var receipt = File.OpenRead(Path.Combine(directory, "result.json"));
            var summary = JsonSerializer.Deserialize<ThrowingGameTerrainSummary>(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            var scale = new ThrowingGameTerrainScale(875d / 2048, 735d / 2048, 1449d / 2048, 786d / 2048, 1.5);
            var terrain = new ThrowingGameTerrainResult(Guid.NewGuid().ToString("N"), source, new(),
                new(ThrowingGamePerspective.Top, 30, true), scale, Path.Combine(directory, "height.png"),
                Path.Combine(directory, "distance.png"), summary, null);
            var control = new ThrowingGameTopCollisionControl(key => key, _ => { });
            var density = Find<ComboBox>(control, "ThrowingGames.Collision.Top.Density")!;
            control.SetTerrain(terrain, new(Density: 384));
            PumpUntil(() => control.WhenReady.IsCompleted);
            Assert.AreEqual(384, density.SelectedValue);
            Assert.IsGreaterThan(141_594, control.CurrentMesh!.TriangleCount);
            Assert.AreEqual(7, density.Items.Count);
            StringAssert.Contains(Find<TextBlock>(control, "ThrowingGames.Collision.Top.Status")!.Text,
                "ThrowingGames.Collision.Top.Stitched");

            density.SelectedValue = 1024;
            PumpUntil(() => control.WhenReady.IsCompleted);
            Assert.IsGreaterThan(520_323, control.CurrentMesh!.Vertices.Length);
            Assert.IsGreaterThan(1_031_188, control.CurrentMesh!.TriangleCount);
            AssertPhotoAlignment(control, source, summary.Crop);

            density.SelectedValue = ThrowingGameTopCollisionSettings.OriginalDensity;
            PumpUntil(() => control.WhenReady.IsCompleted);
            var original = control.CurrentMesh!;
            Assert.IsGreaterThan(589_456, original.Vertices.Length);
            Assert.IsGreaterThan(1_169_376, original.TriangleCount);
            Assert.AreEqual(0d, original.MinHeight);
            Assert.AreEqual(.3692192, original.MaxHeight, 1e-7);
            Assert.AreEqual(2.15787553, original.SpanX, 1e-7);
            Assert.IsTrue(Find<RadioButton>(control, "ThrowingGames.Collision.Top.Texture")!.IsEnabled);

            var viewport = Find<Viewport3D>(control, "ThrowingGames.Collision.Top.Viewport")!;
            var camera = (PerspectiveCamera)viewport.Camera;
            var initialFieldOfView = camera.FieldOfView;
            control.Measure(new Size(1100, 620));
            control.Arrange(new Rect(0, 0, 1100, 620));
            control.UpdateLayout();
            PumpUntil(() => camera.FieldOfView != initialFieldOfView);
            var aspect = viewport.ActualWidth / viewport.ActualHeight;
            var vertical = 2 * Math.Atan(Math.Tan(camera.FieldOfView * Math.PI / 360) / aspect) * 180 / Math.PI;
            Assert.AreEqual(37d, vertical, 1e-7);

            Find<Slider>(control, "ThrowingGames.Collision.Top.HeightFactor")!.Value = .9;
            PumpUntil(() => control.WhenReady.IsCompleted);
            Assert.AreEqual(original.MaxHeight * .9, control.CurrentMesh!.MaxHeight, 1e-7);

            control.SetTerrain(terrain with { Scale = new(.4, .4, .4015, .4, .01) }, new());
            PumpUntil(() => control.WhenReady.IsCompleted);
            StringAssert.Contains(Find<TextBlock>(control, "ThrowingGames.Collision.Top.Status")!.Text,
                "ThrowingGames.Collision.Top.ShortReference");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [STATestMethod]
    public void TopPhotoAndGridStretchAcrossAStitchedSampleAndRespectOpenEdges()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        try
        {
            const int imageSize = 128;
            const int cropSize = 96;
            const int stitchedX = 49;
            const int stitchedY = 50;
            int[] crop = [16, 8, cropSize, cropSize];
            var source = files.File("coordinates.png");
            var pixels = new int[imageSize * imageSize];
            for (var y = 0; y < imageSize; y++)
            for (var x = 0; x < imageSize; x++)
                pixels[y * imageSize + x] = unchecked((int)0xff000050) | (2 * x << 16) | (2 * y << 8);
            var image = BitmapSource.Create(imageSize, imageSize, 96, 96, PixelFormats.Bgra32, null, pixels, imageSize * 4);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var output = File.Create(source)) encoder.Save(output);
            using (var archive = ZipFile.Open(files.File("geometry.npz"), ZipArchiveMode.Create))
            {
                WriteArray(archive, "source_size", "<i8", "(2,)", writer => WriteInts(writer, imageSize, imageSize));
                WriteArray(archive, "native_crop", "<i8", "(4,)", writer => WriteInts(writer, 16, 8, 112, 104));
                WriteArray(archive, "model_size", "<i8", "(2,)", writer => WriteInts(writer, imageSize, imageSize));
                WriteArray(archive, "model_crop", "<i8", "(4,)", writer => WriteInts(writer, 16, 8, 112, 104));
                WriteArray(archive, "height", "<f4", "(96, 96)", writer =>
                {
                    for (var y = 0; y < cropSize; y++)
                    for (var x = 0; x < cropSize; x++)
                        writer.Write(x is >= 24 and < 81 && y is >= 20 and < 85 && (x != stitchedX || y != stitchedY)
                            ? .03f + .001f * x + .0005f * y : float.NaN);
                });
            }
            var summary = new ThrowingGameTerrainSummary(cropSize, cropSize, imageSize, imageSize, crop, false, [], [],
                null, .02, 0, [], 90, null, false, false);
            var terrain = new ThrowingGameTerrainResult(Guid.NewGuid().ToString("N"), source, new(),
                new(ThrowingGamePerspective.Top, 90), null, files.File("height.png"), files.File("distance.png"), summary, null);
            var control = new ThrowingGameTopCollisionControl(key => key, _ => { });
            control.SetTerrain(terrain, new(HeightFactor: .25));
            PumpUntil(() => control.WhenReady.IsCompleted);
            var low = control.CurrentMesh;
            Assert.IsNotNull(low);
            var xAtStitch = stitchedX / (cropSize - 1d) - .5;
            var zAtStitch = stitchedY / (cropSize - 1d) - .5;
            Assert.IsTrue(low.TryGetHeight(xAtStitch, zAtStitch, out var lowHeight));
            Assert.AreEqual(.026, lowHeight, 1e-7);
            Find<RadioButton>(control, "ThrowingGames.Collision.Top.Texture")!.IsChecked = true;
            var plain = RenderFromAbove(control, cropSize * 3, cropSize * 3);
            Find<CheckBox>(control, "ThrowingGames.Collision.Top.Wire")!.IsChecked = true;
            PumpUntil(() => CollisionSurface(control).Material is DiffuseMaterial { Brush: DrawingBrush });
            var withGrid = RenderFromAbove(control, cropSize * 3, cropSize * 3);

            Assert.AreEqual(0, ReadPixel(plain, 15, 15).A);
            Assert.AreEqual(0, ReadPixel(withGrid, 15, 15).A);
            var tintedPixels = 0;
            for (var y = 35; y < 70; y += 3)
            for (var x = 31; x < 71; x += 3)
            {
                var baseline = ReadPixel(plain, 3 * x + 1, 3 * y + 1);
                var grid = ReadPixel(withGrid, 3 * x + 1, 3 * y + 1);
                Assert.IsTrue(baseline.A >= 253 && grid.A >= 253);
                Assert.AreEqual(2 * (crop[0] + x), (double)baseline.R, 2);
                Assert.AreEqual(2 * (crop[1] + y), (double)baseline.G, 2);
                Assert.IsTrue(grid.R >= baseline.R * .77 && grid.G >= baseline.G * .77 && grid.B <= baseline.B + 2);
                if (grid.R + 5 < baseline.R) tintedPixels++;
            }
            Assert.IsGreaterThan(0, tintedPixels, "The grid should draw translucent dark edges over the photo.");

            Find<Slider>(control, "ThrowingGames.Collision.Top.HeightFactor")!.Value = 2;
            Assert.AreEqual(8d, ((ScaleTransform3D)CollisionSurface(control).Transform).ScaleY);
            PumpUntil(() => control.WhenReady.IsCompleted);
            var high = control.CurrentMesh!;
            Assert.IsTrue(high.Indices.SequenceEqual(low.Indices));
            Assert.IsTrue(high.TryGetHeight(xAtStitch, zAtStitch, out var highHeight));
            Assert.AreEqual(lowHeight * 8, highHeight, 1e-7);
            Assert.AreEqual(1d, ((ScaleTransform3D)CollisionSurface(control).Transform).ScaleY);

            Find<CheckBox>(control, "ThrowingGames.Collision.Top.Wire")!.IsChecked = false;
            var stretched = RenderFromAbove(control, cropSize * 3, cropSize * 3);
            var originalPixel = ReadPixel(plain, 3 * stitchedX + 1, 3 * stitchedY + 1);
            var stretchedPixel = ReadPixel(stretched, 3 * stitchedX + 1, 3 * stitchedY + 1);
            Assert.IsTrue(stretchedPixel.A >= 253);
            Assert.AreEqual((double)originalPixel.R, stretchedPixel.R, 2);
            Assert.AreEqual((double)originalPixel.G, stretchedPixel.G, 2);
            Assert.AreEqual(0, ReadPixel(stretched, 15, 15).A);
        }
        finally { SynchronizationContext.SetSynchronizationContext(previous); }
    }

    [STATestMethod]
    public void LauncherStandKeepsPhotoPixelsAlignedWhenMeshEdgesAreMissing()
    {
        const int size = 96;
        var pixels = new int[size * size];
        var heights = new float[pixels.Length];
        for (var y = 0; y < size; y++)
        for (var x = 0; x < size; x++)
        {
            var index = y * size + x;
            pixels[index] = unchecked((int)0xff000050) | (2 * x << 16) | (2 * y << 8);
            heights[index] = x is >= 24 and < 81 && y is >= 20 and < 85 ? .01f * x + .005f * y : float.NaN;
        }

        var frame = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var mesh = ThrowingGameCollisionMesh.Build(size, size, heights, 1, 1, new(), default);
        var layout = new ThrowingGameLayout(ShovelX: .36, ShovelY: .45, ShovelSize: .03, EnemyX: .64, EnemyY: .55);
        var zone = new ThrowingGameObjectZone(ThrowingGameZonePurpose.ShovelMovement, ThrowingGameZoneShape.Rectangle,
            [new(.30, .35), new(.55, .35), new(.55, .65), new(.30, .65)]);
        var scene = ThrowingGameLauncherScene.Create(ThrowingGameCalibrationTrialSurface.Top(mesh, metric: true), layout,
            new(), new([zone]), out var availability);
        Assert.AreEqual(ThrowingGameLauncherAvailability.Ready, availability);
        Assert.IsNotNull(scene);

        var viewport = new ThrowingGameLauncherViewport(new Model3DGroup());
        var geometry = ThrowingGameTopCollisionControl.BuildGeometry(mesh);
        viewport.ShowStand(scene, geometry, frame);
        var view = viewport.Children.OfType<Viewport3D>().Single();
        var models = (Model3DGroup)((ModelVisual3D)view.Children[0]).Content;
        Assert.IsFalse(models.Children.OfType<Model3DGroup>().SelectMany(group => group.Children.OfType<Model3DGroup>())
            .Any(group => group.Children.Contains(ThrowingGameCalibrationViewport.MannequinModel)));
        var terrain = models.Children.OfType<Model3DGroup>()
            .SelectMany(group => group.Children.OfType<GeometryModel3D>())
            .Single(model => ReferenceEquals(model.Geometry, geometry));
        var rendered = RenderFromAbove(terrain, mesh, size * 3, size * 3);

        Assert.AreEqual(0, ReadPixel(rendered, 15, 15).A);
        foreach (var (x, y) in new (int, int)[] { (32, 29), (45, 54), (66, 70), (75, 79) })
        {
            var expected = ReadPixel(frame, x, y);
            var actual = ReadPixel(rendered, 3 * x + 1, 3 * y + 1);
            Assert.IsTrue(actual.A >= 253);
            Assert.AreEqual(expected.R, (double)actual.R, 2);
            Assert.AreEqual(expected.G, (double)actual.G, 2);
            Assert.AreEqual(expected.B, (double)actual.B, 2);
        }
    }

    [DataRow("road", true)]
    [DataRow("hill", true)]
    [DataRow("fantasy", false)]
    [TestMethod]
    [TestCategory("LiveTerrainAssets")]
    public void ExistingLandscapeArchivesKeepOpenSkyAndContinuousSurfaces(string caseName, bool hasSky)
    {
        var roomDirectory = Environment.GetEnvironmentVariable("LOPATA_COLLISION_STAND_TERRAIN");
        if (string.IsNullOrWhiteSpace(roomDirectory))
            Assert.Inconclusive("Set the existing room terrain directory to locate the other saved terrain cases.");
        var directory = Path.Combine(Path.GetDirectoryName(roomDirectory)!, caseName);
        using var receipt = File.OpenRead(Path.Combine(directory, "result.json"));
        var summary = JsonSerializer.Deserialize<ThrowingGameTerrainSummary>(receipt, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var terrain = new ThrowingGameTerrainResult(Guid.NewGuid().ToString("N"), string.Empty, new(),
            new(ThrowingGamePerspective.Top, 90), null, Path.Combine(directory, "height.png"),
            Path.Combine(directory, "distance.png"), summary, null);
        var map = ThrowingGameCollisionMesh.Read(terrain);
        Assert.AreEqual(0, map.StitchedSamples);
        var mesh = map.Build(new());
        Assert.IsGreaterThan(0, mesh.TriangleCount);
        Assert.AreEqual(!hasSky, mesh.TryGetHeight(0, -.45 * mesh.SpanZ, out _));
    }

    private static void AssertPhotoAlignment(ThrowingGameTopCollisionControl control, string source, int[] crop)
    {
        Find<RadioButton>(control, "ThrowingGames.Collision.Top.Texture")!.IsChecked = true;
        var rendered = RenderFromAbove(control, crop[2], crop[3]);
        var grid = Find<CheckBox>(control, "ThrowingGames.Collision.Top.Wire")!;
        grid.IsChecked = true;
        PumpUntil(() => CollisionSurface(control).Material is DiffuseMaterial { Brush: DrawingBrush });
        var renderedWithGrid = RenderFromAbove(control, crop[2], crop[3]);
        grid.IsChecked = false;
        var original = new FormatConvertedBitmap(ThrowingGamePerspectiveRaster.ReadImage(source), PixelFormats.Bgra32, null, 0);
        foreach (var (x, y) in new (int, int)[] { (400, 510), (520, 599) })
        {
            var expected = ReadPixel(original, crop[0] + x, crop[1] + y);
            var actual = ReadPixel(rendered, x, y);
            Assert.IsTrue(actual.A >= 253);
            Assert.AreEqual(expected.R, (double)actual.R, 4);
            Assert.AreEqual(expected.G, (double)actual.G, 4);
            Assert.AreEqual(expected.B, (double)actual.B, 4);
            var overlay = ReadPixel(renderedWithGrid, x, y);
            Assert.IsTrue(overlay.A >= 253);
            Assert.IsTrue(DiffersByAtMostGridOpacity(actual.R, overlay.R, 41)
                && DiffersByAtMostGridOpacity(actual.G, overlay.G, 46)
                && DiffersByAtMostGridOpacity(actual.B, overlay.B, 45));
        }

        static bool DiffersByAtMostGridOpacity(int photo, int overlay, int ink) =>
            Math.Abs(photo - overlay) <= Math.Abs(photo - ink) * .22 + 5;
    }

    private static GeometryModel3D CollisionSurface(ThrowingGameTopCollisionControl control)
    {
        var viewport = Find<Viewport3D>(control, "ThrowingGames.Collision.Top.Viewport")!;
        var model = (Model3DGroup)((ModelVisual3D)viewport.Children[0]).Content;
        return model.Children.OfType<GeometryModel3D>().Single();
    }

    private static BitmapSource RenderFromAbove(ThrowingGameTopCollisionControl control, int width, int height) =>
        RenderFromAbove(CollisionSurface(control), control.CurrentMesh!, width, height);

    private static BitmapSource RenderFromAbove(GeometryModel3D surface, ThrowingGameCollisionMesh mesh, int width, int height)
    {
        var model = new Model3DGroup();
        model.Children.Add(new AmbientLight(Colors.White));
        model.Children.Add(new GeometryModel3D(surface.Geometry, surface.Material));
        var camera = new OrthographicCamera(new(0, mesh.MaxHeight + 2, 0), new(0, -1, 0), new(0, 0, -1), mesh.SpanX);
        var viewport = new Viewport3D { Camera = camera };
        viewport.Children.Add(new ModelVisual3D { Content = model });
        viewport.Measure(new Size(width, height));
        viewport.Arrange(new Rect(0, 0, width, height));
        viewport.UpdateLayout();
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(viewport);
        return bitmap;
    }

    private static Color ReadPixel(BitmapSource image, int x, int y)
    {
        var bgra = new byte[4];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), bgra, bgra.Length, 0);
        return Color.FromArgb(bgra[3], bgra[2], bgra[1], bgra[0]);
    }

    [STATestMethod]
    public void TopToolbarUsesTheCurrentThemeForCaptionsAndDensityPopup()
    {
        var control = new ThrowingGameTopCollisionControl(key => key, _ => { });
        var owner = new Window { Content = control };
        var density = Find<ComboBox>(control, "ThrowingGames.Collision.Top.Density")!;
        var reset = Find<Button>(control, "ThrowingGames.Collision.Top.ResetView")!;
        var captions = new Control[]
        {
            density, reset, Find<RadioButton>(control, "ThrowingGames.Collision.Top.Clay")!,
            Find<RadioButton>(control, "ThrowingGames.Collision.Top.Texture")!,
            Find<CheckBox>(control, "ThrowingGames.Collision.Top.Wire")!
        };
        try
        {
            owner.Resources["TextPrimaryBrush"] = new SolidColorBrush(Colors.WhiteSmoke);
            owner.Resources["PanelBrush"] = new SolidColorBrush(Colors.MidnightBlue);
            owner.Resources["SecondaryButtonBackgroundBrush"] = new SolidColorBrush(Colors.DarkSlateBlue);
            owner.Measure(new Size(1000, 700));
            foreach (var caption in captions)
                Assert.AreEqual(Colors.WhiteSmoke, ((SolidColorBrush)caption.Foreground).Color);
            density.ApplyTemplate();
            var popup = (Popup)density.Template.FindName("PART_Popup", density);
            Assert.AreEqual(Colors.MidnightBlue, ((SolidColorBrush)((Border)popup.Child).Background).Color);
            reset.ApplyTemplate();
            var frame = (Border)reset.Template.FindName("Frame", reset);
            Assert.AreEqual(Colors.DarkSlateBlue, ((SolidColorBrush)frame.Background).Color);

            owner.Resources["TextPrimaryBrush"] = new SolidColorBrush(Colors.Black);
            owner.Resources["PanelBrush"] = new SolidColorBrush(Colors.WhiteSmoke);
            owner.Resources["SecondaryButtonBackgroundBrush"] = new SolidColorBrush(Colors.Gainsboro);
            foreach (var caption in captions)
                Assert.AreEqual(Colors.Black, ((SolidColorBrush)caption.Foreground).Color);
            Assert.AreEqual(Colors.WhiteSmoke, ((SolidColorBrush)((Border)popup.Child).Background).Color);
            Assert.AreEqual(Colors.Gainsboro, ((SolidColorBrush)frame.Background).Color);
        }
        finally { owner.Close(); }
    }

    private static ThrowingGamesProjectControl SidePage(ThrowingGameProjects store, ThrowingGameProject game)
    {
        var page = CreatePage(store, game);
        var begin = Find<Button>(page, "ThrowingGames.World.Next")!;
        PumpUntil(() => begin.IsEnabled);
        Click(begin);
        Advance(page);
        Advance(page);
        PumpUntil(() => Find<ThrowingGameSideCollisionControl>(page)?.IsEnabled == true);
        return page;
    }

    private static ThrowingGamesProjectControl CreatePage(ThrowingGameProjects store, ThrowingGameProject game) =>
        new(key => key, () => { }, () => { }, game, store);

    private static ThrowingGameProject CreateScene(string path, ThrowingGamePerspective view, ThrowingGameProjects store, ThrowingGameLayout layout)
    {
        const int size = 128;
        var pixels = Enumerable.Repeat(new byte[] { 80, 70, 90, 255 }, size * size).SelectMany(pixel => pixel).ToArray();
        var image = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using (var stream = File.Create(path)) encoder.Save(stream);
        return store.SaveWorld(store.Create("Collision stage test"), new(view), path, layout);
    }

    internal static void WriteArray(ZipArchive zip, string name, string type, string shape, Action<BinaryWriter> write)
    {
        using var writer = new BinaryWriter(zip.CreateEntry(name + ".npy").Open(), Encoding.ASCII);
        var header = Encoding.ASCII.GetBytes($"{{'descr': '{type}', 'fortran_order': False, 'shape': {shape}, }}\n");
        writer.Write((byte)0x93);
        writer.Write("NUMPY"u8);
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write((ushort)header.Length);
        writer.Write(header);
        write(writer);
    }

    internal static void WriteInts(BinaryWriter writer, params long[] values)
    {
        foreach (var value in values) writer.Write(value);
    }

    private static T? Find<T>(DependencyObject parent, string? id = null) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(parent).OfType<T>()
            .SingleOrDefault(item => id is null || AutomationProperties.GetAutomationId(item) == id);

    private static void AssertStartScreenStep(ThrowingGameProjects store, ThrowingGameProject project,
        ThrowingGamesProjectControl page, ThrowingGamePerspective view)
    {
        Assert.AreEqual("ThrowingGames.World.Next", Find<Button>(page, "ThrowingGames.Project.StageNext")!.Content);
        Advance(page);
        Assert.IsNotNull(Find<ThrowingGameStartEditor>(page, "ThrowingGames.StartScreen.Editor"));
        Assert.AreEqual(new ThrowingGameEditorStep("StartScreen", view, HubUnlocked: true), store.ReadEditorStep(project));

        var reopened = CreatePage(store, project);
        var restore = reopened.RestoreEditorStepAsync();
        PumpUntil(() => restore.IsCompleted);
        restore.GetAwaiter().GetResult();
        Assert.IsNotNull(Find<ThrowingGameStartEditor>(reopened, "ThrowingGames.StartScreen.Editor"));

        Assert.IsTrue(page.TryHandleBack());
        Assert.IsNotNull(Find<UserControl>(page, "ThrowingGames.ProjectHub.AudioWorkspace"));
    }

    private static void AssertAudioRows(ThrowingGamesProjectControl page, params string[] launchSounds)
    {
        const string prefix = "ThrowingGames.Audio.Row.";
        var workspace = Find<UserControl>(page, "ThrowingGames.ProjectHub.AudioWorkspace")!;
        var rows = ScenarioNavigationTests.LogicalDescendants(workspace).OfType<TextBlock>()
            .Select(AutomationProperties.GetAutomationId)
            .Where(id => id.StartsWith(prefix, StringComparison.Ordinal))
            .Select(id => id[prefix.Length..]).ToArray();
        string[] expected = [.. launchSounds, "ObjectImpact", "TerrainImpact", "PartCollision", "ShovelBreak",
            "Flyby", "AimLock", "Domino", "Music"];
        CollectionAssert.AreEqual(expected, rows);
    }

    private static void Advance(ThrowingGamesProjectControl page)
    {
        PumpUntil(() => Find<Button>(page, "ThrowingGames.Project.StageNext")?.IsEnabled == true);
        Click(Find<Button>(page, "ThrowingGames.Project.StageNext")!);
    }

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    private static void PumpUntil(Func<bool> ready)
    {
        if (ready()) return;
        var frame = new DispatcherFrame();
        var elapsed = Stopwatch.StartNew();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { if (ready() || elapsed.Elapsed > TimeSpan.FromSeconds(8)) frame.Continue = false; };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); }
        Assert.IsTrue(ready(), "The collision stage did not finish updating.");
    }
}
