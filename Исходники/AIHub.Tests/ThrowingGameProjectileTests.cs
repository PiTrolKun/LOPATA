using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.ThrowingGames;
using Button = System.Windows.Controls.Button;
using Point = System.Windows.Point;
using Slider = System.Windows.Controls.Slider;
using TextBox = System.Windows.Controls.TextBox;
using Vector = System.Windows.Vector;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameProjectileTests
{
    [TestMethod]
    public void DirectDropEmbedsAndOnlyOneContactReducesBladeDurability()
    {
        var settings = new ThrowingGameProjectileSettings();
        Assert.AreEqual(10.1, settings.MassKg);
        Assert.AreEqual(new ThrowingGameProjectilePoint(), settings.Center);
        var trial = new ThrowingGameProjectileTrial(settings, 90, () => throw new AssertFailedException("Guaranteed contact used randomness."));
        var impacts = new List<ThrowingGameProjectileImpact>();
        trial.Impact += impacts.Add;
        Finish(trial);
        Assert.HasCount(1, impacts);
        Assert.AreEqual(ThrowingGameProjectilePart.Blade, impacts[0].Part);
        Assert.IsTrue(impacts[0].Tip && impacts[0].Stuck);
        Assert.AreEqual(99, trial.BladeRemaining);
        Assert.AreEqual(60, trial.HandleRemaining);
    }

    [TestMethod]
    public void TenDegreeContactRollsAndHandleContactDoesNotPenetrate()
    {
        var settings = new ThrowingGameProjectileSettings { ContactDamage = 8, BladeDurability = 4, HandleDurability = 6 };
        var rolled = 0;
        Assert.AreEqual(.9, settings.PenetrationChance(10), 1e-8);
        var angled = new ThrowingGameProjectileTrial(settings, 79.5, () => { rolled++; return .95; });
        var impact = First(angled);
        Assert.IsTrue(impact.Tip);
        Assert.IsFalse(impact.Stuck);
        Assert.IsGreaterThan(10d, impact.Deviation);
        Assert.AreEqual(settings.PenetrationChance(impact.Deviation), impact.Chance, 1e-8);
        Assert.AreEqual(1, rolled);
        Assert.AreEqual(0, angled.BladeRemaining);
        Assert.AreEqual(6, angled.HandleRemaining);
        Assert.AreEqual(4, impact.Damage);

        var sideways = First(new ThrowingGameProjectileTrial(settings with { Center = new(.18138, .88408, .04097) },
            0, () => throw new AssertFailedException("Handle penetration used randomness.")));
        Assert.AreEqual(ThrowingGameProjectilePart.Handle, sideways.Part);
        Assert.IsFalse(sideways.Stuck);
        Assert.AreEqual(6, sideways.Damage);
    }

    [TestMethod]
    public void CenterStaysFixedAtTheWorldPivotAndChangesInertia()
    {
        var pivot = new Point3D(.03, 1.2, -.06);
        var center = new ThrowingGameProjectilePoint().ToPoint();
        var atPivot = ThrowingGameProjectileTrial.PoseAt(center, pivot, new Quaternion(new(1, 2, 1), 93)).Transform(center);
        Assert.AreEqual(0d, (atPivot - pivot).Length, 1e-10);
        var axis = new Vector3D(1, 2, 1);
        var baseline = ThrowingGameProjectileMassDistribution.Create(10.1, center).Inertia;
        var heavier = ThrowingGameProjectileMassDistribution.Create(20.2, center).Inertia;
        Assert.AreEqual(0d, (2 * baseline.Transform(axis) - heavier.Transform(axis)).Length, 1e-10);
        Assert.AreNotEqual(baseline, ThrowingGameProjectileMassDistribution.Create(10.1, new(.065, .57, 0)).Inertia);
    }

    [TestMethod]
    public void MostMassStaysNearTheSelectedPointAndTheWeightedCentroidMatchesIt()
    {
        const double mass = 10.1;
        var background = ThrowingGameProjectileMassDistribution.BackgroundCenter;
        var vertices = ThrowingGameProjectileGeometry.Hulls.SelectMany(hull => hull.Vertices());
        foreach (var center in vertices.Append(new(.015, .275, 0)).Append(new(.18138, .88408, .04097)))
        {
            var distribution = ThrowingGameProjectileMassDistribution.Create(mass, center);
            Assert.AreEqual(mass, distribution.BackgroundMass + distribution.ConcentratedMass, 1e-10);
            Assert.IsGreaterThan(.75 * mass - 1e-10, distribution.ConcentratedMass);
            Assert.IsLessThan(.04 + 1e-10, (distribution.Concentration - center).Length);
            Assert.IsTrue(ThrowingGameProjectileGeometry.Hulls.Any(hull =>
                ThrowingGameProjectileCenterConstraint.Clearance(hull, distribution.Concentration) >= -1e-9));
            var weighted = ((Vector3D)background * distribution.BackgroundMass +
                (Vector3D)distribution.Concentration * distribution.ConcentratedMass) / mass;
            Assert.AreEqual(0d, ((Point3D)weighted - center).Length, 1e-8);
            Assert.IsTrue(distribution.Inertia.HasInverse);
        }
    }

    [TestMethod]
    public void FlatDropStartsAtTheHoverPoseAndCentersTiltOppositeWaysInAir()
    {
        var settings = new ThrowingGameProjectileSettings();
        var blade = new ThrowingGameProjectileTrial(settings with { Center = new(-.0578, .08501, .01569) }, 0);
        var gripSettings = settings with { Center = new(.17, .89, 0) };
        var grip = new ThrowingGameProjectileTrial(gripSettings, 0);
        var shortDrop = new ThrowingGameProjectileTrial(gripSettings, 0, clearance: .70);
        var reference = ThrowingGameProjectileTrial.HorizontalReleasePose(2);
        var vertices = ThrowingGameProjectileGeometry.Hulls.SelectMany(hull => hull.Vertices()).ToArray();
        Assert.AreEqual(2, vertices.Min(point => reference.Transform(point).Y), 1e-10);
        Assert.AreEqual(.70, vertices.Min(point => shortDrop.Pose.Transform(point).Y), 1e-10);
        foreach (var vertex in vertices)
        {
            Assert.AreEqual(0d, (reference.Transform(vertex) - blade.Pose.Transform(vertex)).Length, 1e-10);
            Assert.AreEqual(0d, (reference.Transform(vertex) - grip.Pose.Transform(vertex)).Length, 1e-10);
        }

        var shaft = new Vector3D(.17, .89, 0);
        blade.Step();
        grip.Step();
        Assert.AreEqual(0d, blade.AirTurn, 1e-5);
        Assert.AreEqual(0d, grip.AirTurn, 1e-5);
        for (var index = 0; index < 132; index++)
        {
            blade.Step();
            grip.Step();
        }
        Assert.IsNull(blade.SecondsAfterFirstImpact);
        Assert.IsNull(grip.SecondsAfterFirstImpact);
        Assert.IsGreaterThan(.005, blade.Pose.Transform(shaft).Y);
        Assert.IsLessThan(-.005, grip.Pose.Transform(shaft).Y);
        Assert.AreEqual(ThrowingGameProjectilePart.Blade, First(blade).Part);
        Assert.AreEqual(ThrowingGameProjectilePart.Handle, First(grip).Part);
        Assert.IsGreaterThan(10d, blade.AirTurn);
        Assert.IsGreaterThan(10d, grip.AirTurn);
        _ = First(shortDrop);
        Assert.IsGreaterThan(4 * shortDrop.AirTurn, grip.AirTurn);
        for (var index = 0; index < 120; index++)
        {
            blade.Step();
            grip.Step();
        }
        Assert.IsGreaterThan(5d, Math.Abs(blade.PeakTurn - grip.PeakTurn));
    }

    [TestMethod]
    public void FlatDropAtTheBoundaryStaysFiniteAcrossMassRange()
    {
        var center = new ThrowingGameProjectilePoint(0, 0, -.03);
        var light = new ThrowingGameProjectileTrial(new() { MassKg = .01, Center = center }, 0, () => .999);
        var heavy = new ThrowingGameProjectileTrial(new() { MassKg = 10000, Center = center }, 0, () => .999);
        var sample = new Point3D(.17, .89, 0);
        Assert.AreEqual(0d, (light.Pose.Transform(sample) - heavy.Pose.Transform(sample)).Length, 1e-10);
        for (var index = 0; index < 960; index++)
        {
            light.Step();
            heavy.Step();
            Assert.IsTrue(double.IsFinite((light.Pose.Transform(sample) - heavy.Pose.Transform(sample)).Length));
        }
        Assert.IsNotNull(light.SecondsAfterFirstImpact);
        Assert.IsNotNull(heavy.SecondsAfterFirstImpact);
        Assert.IsLessThan(heavy.SecondsAfterFirstImpact.Value, light.SecondsAfterFirstImpact.Value);
        Assert.IsTrue(double.IsFinite(light.PeakTurn) && double.IsFinite(light.PeakRebound));
    }

    [TestMethod]
    [DataRow(-.0721, .09710, .01348, 0d, 2d, false)]
    [DataRow(-.0721, .09710, .01348, 0d, 3d, false)]
    [DataRow(-.0721, .09710, .01348, 67d, 3d, true)]
    [DataRow(.12, .96, .045, 0d, 2d, true)]
    public void ContactReboundsWhenNeededAndSettlesWithoutRepeatedWear(double x, double y, double z,
        double angle, double height, bool expectsVisibleRebound)
    {
        var trial = new ThrowingGameProjectileTrial(new() { Center = new(x, y, z) }, angle, () => .999, height);
        var impacts = new List<ThrowingGameProjectileImpact>();
        trial.Impact += impacts.Add;
        Finish(trial);

        Assert.IsTrue(trial.Resting);
        Assert.IsTrue(trial.SecondsAfterFirstImpact is > 0 and < 2);
        Assert.IsTrue(impacts.Count is > 0 and <= 6);
        if (expectsVisibleRebound) Assert.IsGreaterThan(.02, trial.PeakRebound);
        var restPose = trial.Pose;
        var floor = ThrowingGameProjectileGeometry.Hulls.SelectMany(hull => hull.Vertices())
            .Min(point => restPose.Transform(point).Y);
        Assert.AreEqual(0, floor, 1e-8);
        var count = impacts.Count;
        for (var index = 0; index < 960; index++) trial.Step();
        Assert.AreEqual(restPose, trial.Pose);
        Assert.HasCount(count, impacts);
    }

    [TestMethod]
    public void HorizontalThrowStartsLevelMovesBladeFirstAndDropsWithoutContinuingThrust()
    {
        var settings = new ThrowingGameProjectileSettings { Center = new(-.0721, .09710, .01348) };
        var drop = new ThrowingGameProjectileTrial(settings, 0, () => .999);
        var launched = new ThrowingGameProjectileTrial(settings, 45, () => .999, horizontalThrow: true);
        Assert.AreEqual(0d, launched.StartInclination);
        Assert.AreEqual(drop.Pose, launched.Pose);
        var center = settings.Center.ToPoint();
        var start = launched.Pose.Transform(center);
        var direction = launched.EstimatedTravel;
        direction.Normalize();

        for (var index = 0; index < 60; index++) { launched.Step(); drop.Step(); }
        var quarter = launched.Pose.Transform(center);
        for (var index = 0; index < 60; index++) { launched.Step(); drop.Step(); }
        var half = launched.Pose.Transform(center);
        Assert.IsNull(launched.SecondsAfterFirstImpact);
        Assert.IsGreaterThan(.4, Vector3D.DotProduct(quarter - start, direction));
        Assert.IsGreaterThan(.85, Vector3D.DotProduct(half - drop.Pose.Transform(center), direction));
        Assert.IsLessThan(.02, Vector3D.DotProduct((half - quarter) - (quarter - start), direction));
        Assert.IsGreaterThan(.8, quarter.Y - half.Y);

        Finish(launched);
        Assert.IsTrue(launched.Resting);
        Assert.IsGreaterThan(1d, Vector3D.DotProduct(launched.Pose.Transform(center) - start, direction));
    }

    [STATestMethod]
    public void ProjectStoresBothAcceptedTexturesAndKeepsSettingsAcrossWorldChanges()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Projectile texture round-trip");
        Assert.AreEqual(new ThrowingGameProjectileSettings(), ThrowingGameProjects.ReadProjectile(project));
        var metal = files.File("metal.png");
        var wood = files.File("wood.png");
        WriteTexture(metal, 55);
        WriteTexture(wood, 171);
        var changed = new ThrowingGameProjectileSettings
        {
            MassKg = 9.5, BladeDurability = 141, HandleDurability = 78, ContactDamage = 2,
            GuaranteedDeviation = 12, ChanceAtThreshold = 70, Center = new(.04, .31, .01)
        };
        project = store.SaveProjectile(project, changed, new(metal, wood));
        project = store.SaveWorld(project, new(ThrowingGamePerspective.Top), null);
        var reopened = store.Load(project.Id);
        var settings = ThrowingGameProjects.ReadProjectile(reopened);
        Assert.AreEqual(changed, settings with { Textures = null });
        var assets = store.ResolveProjectileTextures(reopened, settings);
        Assert.IsNotNull(assets);
        CollectionAssert.AreEqual(File.ReadAllBytes(metal), File.ReadAllBytes(assets.Metal));
        CollectionAssert.AreEqual(File.ReadAllBytes(wood), File.ReadAllBytes(assets.Wood));
        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveProjectile(project, settings with { MassKg = 0 }));
        Assert.AreEqual(settings, ThrowingGameProjects.ReadProjectile(store.Load(project.Id)));
    }

    [TestMethod]
    public void AgentDraftWithProjectileUsesTheProjectLibraryAndTheSameSettings()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var scenario = ScenarioNavigationCatalog.ThrowingGames;
        using var input = JsonDocument.Parse("""
            { "title":"Projectile draft", "projectile": { "massKg": 18, "chanceAtThreshold": 72 },
              "roundTarget": { "diameterInShovels": 3, "centerSoftness": 80, "points": 5 } }
            """);
        var info = JsonSerializer.SerializeToElement(AgentProjects.Describe(scenario));
        Assert.IsTrue(info.GetProperty("dataSchema").GetProperty("properties").TryGetProperty("projectile", out _));
        Assert.IsTrue(info.GetProperty("dataSchema").GetProperty("properties").TryGetProperty("roundTarget", out _));
        var response = JsonSerializer.SerializeToElement(AgentProjects.Create(scenario, input.RootElement));
        var project = new ThrowingGameProjects().Load(response.GetProperty("projectId").GetString()!);
        var settings = ThrowingGameProjects.ReadProjectile(project);
        Assert.AreEqual(18d, settings.MassKg);
        Assert.AreEqual(72d, settings.ChanceAtThreshold);
        Assert.AreEqual(100, settings.BladeDurability);
        Assert.AreEqual(new ThrowingGameRoundTargetSettings(3, 80, 5), ThrowingGameProjects.ReadRoundTarget(project));
    }

    [TestMethod]
    public void RoundTargetCopiesFaceAndReopensTheAuthoredSettings()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var face = files.File("face.png");
        WriteTexture(face, 89);
        var store = new ThrowingGameProjects();
        var project = store.Create("Round target artwork");
        Assert.AreEqual(new ThrowingGameRoundTargetSettings(), ThrowingGameProjects.ReadRoundTarget(project));
        var authored = new ThrowingGameRoundTargetSettings(2.5, 72, 12, Placed: true,
            Stretch: true, Zoom: 1.4, OffsetX: -.5, OffsetY: .6);
        store.SaveRoundTarget(project, authored, face);
        var reopened = store.Load(project.Id);
        var saved = ThrowingGameProjects.ReadRoundTarget(reopened);
        Assert.AreEqual(authored, saved with { FaceFile = null });
        var imported = store.ResolveRoundTargetFace(reopened, saved);
        Assert.IsNotNull(imported);
        CollectionAssert.AreEqual(File.ReadAllBytes(face), File.ReadAllBytes(imported));
        File.Delete(face);
        Assert.IsTrue(File.Exists(imported));
        Assert.ThrowsExactly<InvalidDataException>(() => store.SaveRoundTarget(reopened, saved with { CenterSoftness = 101 }));
    }

    [TestMethod]
    public void AgentDraftLauncherIsOptionalAndRejectsOutOfRangeValues()
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var scenario = ScenarioNavigationCatalog.ThrowingGames;
        var properties = JsonSerializer.SerializeToElement(AgentProjects.Describe(scenario))
            .GetProperty("dataSchema").GetProperty("properties");
        Assert.IsTrue(properties.TryGetProperty("launcher", out _));
        var store = new ThrowingGameProjects();

        var defaults = Create("""{ "title":"Launcher default draft" }""");
        Assert.IsNull(defaults.Scene["launcher"]);
        Assert.AreEqual(new ThrowingGameLauncherSettings(), ThrowingGameProjects.ReadLauncher(defaults));
        var configured = Create("""
            { "title":"Launcher custom draft", "launcher": { "forceKgf": 47.5, "runBoostPercent": 17.5 } }
            """);
        Assert.AreEqual(new ThrowingGameLauncherSettings(47.5, 17.5), ThrowingGameProjects.ReadLauncher(configured));

        Assert.ThrowsExactly<InvalidDataException>(() => Create("""
            { "title":"Launcher invalid force", "launcher": { "forceKgf": 101 } }
            """));
        Assert.ThrowsExactly<InvalidDataException>(() => Create("""
            { "title":"Launcher invalid boost", "launcher": { "runBoostPercent": 31 } }
            """));

        ThrowingGameProject Create(string text)
        {
            using var input = JsonDocument.Parse(text);
            var response = JsonSerializer.SerializeToElement(AgentProjects.Create(scenario, input.RootElement));
            return store.Load(response.GetProperty("projectId").GetString()!);
        }
    }

    [STATestMethod]
    public void TexturesPreviewOnTheExistingMeshAndBecomePendingOnlyAfterApply()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var metal = files.File("metal.png");
        var wood = files.File("wood.png");
        WriteTexture(metal, 55);
        WriteTexture(wood, 171);
        var texture = new ThrowingGameProjectileTextures(metal, wood);
        var editor = new ThrowingGameProjectileControl(key => key, new(), null, (_, _) => Task.FromResult(texture));
        var viewport = ScenarioNavigationTests.LogicalDescendants(editor).OfType<ThrowingGameProjectileViewport>().Single();
        var baseline = Render();

        Click("Generate");
        var preview = Render();
        Assert.IsFalse(baseline.AsSpan().SequenceEqual(preview), "The material must render on the same 3D model.");
        Assert.IsNull(editor.AcceptedImport);
        Click("DiscardTexture");
        Assert.IsTrue(baseline.AsSpan().SequenceEqual(Render()));

        Click("Generate");
        Click("ApplyTexture");
        Assert.AreEqual(texture, editor.AcceptedImport);

        void Click(string name)
        {
            var button = ScenarioNavigationTests.LogicalDescendants(editor).OfType<System.Windows.Controls.Button>()
                .Single(item => AutomationProperties.GetAutomationId(item) == "ThrowingGames.Projectile." + name);
            Assert.IsTrue(button.IsEnabled);
            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }

        byte[] Render()
        {
            const int width = 400;
            const int height = 400;
            viewport.Measure(new System.Windows.Size(width, height));
            viewport.Arrange(new Rect(0, 0, width, height));
            viewport.UpdateLayout();
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(viewport);
            var pixels = new byte[width * height * 4];
            bitmap.CopyPixels(pixels, width * 4, 0);
            return pixels;
        }
    }

    [STATestMethod]
    public void HorizontalEditorDragConstrainsTheSphereAndSlidersKeepExactEntry()
    {
        var rest = ThrowingGameProjectileViewport.RestPose;
        var tip = rest.Transform(new Point3D(0, 0, 0));
        var end = rest.Transform(new Point3D(.13, .89, 0));
        Assert.IsGreaterThan(tip.X, end.X);
        Assert.AreEqual(tip.Y, end.Y, 1e-10);
        var editor = new ThrowingGameProjectileControl(key => key, new(), null, null);
        var children = ScenarioNavigationTests.LogicalDescendants(editor).ToArray();
        var viewport = children.OfType<ThrowingGameProjectileViewport>().Single();
        viewport.Measure(new System.Windows.Size(650, 400));
        viewport.Arrange(new Rect(0, 0, 650, 400));
        viewport.UpdateLayout();
        var center = editor.Settings.Center;
        viewport.MoveCenter(center.ToPoint(), new Vector(300, -110));
        Assert.AreNotEqual(center, editor.Settings.Center);
        Assert.IsTrue(ThrowingGameProjectileCenterConstraint.Contains(editor.Settings.Center));
        Assert.IsTrue(editor.IsInputValid);
        var atDepth = ThrowingGameProjectileCenterConstraint.AdjustDepth(editor.Settings.Center.ToPoint(), .5);
        Assert.AreEqual(editor.Settings.Center.X, atDepth.X);
        Assert.AreEqual(editor.Settings.Center.Y, atDepth.Y);
        Assert.IsTrue(ThrowingGameProjectileCenterConstraint.Contains(atDepth));

        var mass = Find<TextBox>("Mass");
        var slider = Find<Slider>("Mass.Slider");
        slider.Value = 20;
        Assert.AreEqual(20d, editor.Settings.MassKg);
        mass.Text = "325";
        Assert.AreEqual(325d, slider.Value);
        Assert.AreEqual(325d, editor.Settings.MassKg);
        Find<Button>("ResetCenter").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual(center, editor.Settings.Center);

        T Find<T>(string id) where T : DependencyObject => children.OfType<T>()
            .Single(child => AutomationProperties.GetAutomationId(child) == "ThrowingGames.Projectile." + id);
    }

    [STATestMethod]
    public void TextureAtlasMapsEveryFaceAndReplacesTransparentBackgroundWithMaterial()
    {
        var model = ThrowingGameProjectileModel.Create(atlas: true);
        for (var index = 0; index < model.Children.Count; index++)
        {
            var geometry = (MeshGeometry3D)((GeometryModel3D)model.Children[index]).Geometry;
            Assert.AreEqual(geometry.Positions.Count, geometry.TextureCoordinates.Count);
            for (var triangle = 0; triangle < geometry.TriangleIndices.Count; triangle += 3)
            {
                var a = geometry.TextureCoordinates[geometry.TriangleIndices[triangle]];
                var b = geometry.TextureCoordinates[geometry.TriangleIndices[triangle + 1]];
                var c = geometry.TextureCoordinates[geometry.TriangleIndices[triangle + 2]];
                Assert.IsGreaterThan(1e-8, Math.Abs(Vector.CrossProduct(b - a, c - a)));
                Assert.IsTrue(ThrowingGameProjectileAtlas.IsSurface(new((a.X + b.X + c.X) / 3, (a.Y + b.Y + c.Y) / 3),
                    wood: index > 0));
            }
        }

        const int size = 100;
        var pixels = new byte[size * size * 4];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 205;
            pixels[offset + 1] = 20;
            pixels[offset + 2] = 245;
        }
        var seed = Enumerable.Range(0, size * size)
            .First(index => ThrowingGameProjectileAtlas.IsSurface(new Point((index % size + .5) / size, (index / size + .5) / size), false)) * 4;
        pixels[seed] = 80;
        pixels[seed + 1] = 145;
        pixels[seed + 2] = 194;
        pixels[seed + 3] = 255;
        var source = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var result = ThrowingGameProjectileTextureCoverage.Fill(source, wood: false, atlas: true);
        result.CopyPixels(pixels, size * 4, 0);
        Assert.IsTrue(Enumerable.Range(0, size * size).All(i => pixels[i * 4] == 80
            && pixels[i * 4 + 1] == 145 && pixels[i * 4 + 2] == 194));
    }

    private static void Finish(ThrowingGameProjectileTrial trial)
    {
        for (var index = 0; index < 1800 && !trial.Finished; index++) trial.Step();
    }

    private static ThrowingGameProjectileImpact First(ThrowingGameProjectileTrial trial)
    {
        ThrowingGameProjectileImpact? first = null;
        trial.Impact += impact => first ??= impact;
        for (var index = 0; index < 1800 && first is null; index++) trial.Step();
        return first ?? throw new AssertFailedException("Expected a contact.");
    }

    private static void WriteTexture(string path, byte shade)
    {
        var raster = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgr24, null, new[] { shade, shade, shade }, 3);
        var image = new PngBitmapEncoder();
        image.Frames.Add(BitmapFrame.Create(raster));
        using var stream = File.Create(path);
        image.Save(stream);
    }
}
