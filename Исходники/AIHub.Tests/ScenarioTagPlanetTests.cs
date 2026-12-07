using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using static AIHub.Tests.ScenarioNavigationTests;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ScenarioTagPlanetTests
{
    [TestMethod]
    public void FastRotationHumStaysQuietAndFadesToSilence()
    {
        var source = new ScenarioTagPlanetSound.Hum();
        var buffer = new float[44100 / 2];
        source.Follow(ScenarioTagPlanetOrbit.AutoSpeed);
        Assert.AreEqual(0, source.Read(buffer, 0, buffer.Length));

        source.Follow(4);
        Assert.AreEqual(buffer.Length, source.Read(buffer, 0, buffer.Length));
        var peak = buffer.Max(Math.Abs);
        Assert.IsTrue(peak > .01f && peak <= ScenarioTagPlanetSound.Hum.MaxAmplitude);

        source.Follow(0);
        Assert.AreEqual(buffer.Length, source.Read(buffer, 0, buffer.Length));
        Assert.IsTrue(buffer.TakeLast(2000).Max(Math.Abs) < peak * .04);
        source.Follow(0);
        source.Read(buffer, 0, buffer.Length);
        Assert.AreEqual(0, source.Read(buffer, 0, buffer.Length));

        if (CaptureDirectory() is not { } output) return;
        var hum = new ScenarioTagPlanetSound.Hum();
        var pcm = hum.ToWaveProvider16();
        using var sample = new WaveFileWriter(Path.Combine(output, "orbit-hum.wav"), pcm.WaveFormat);
        var block = new byte[pcm.WaveFormat.AverageBytesPerSecond / 50];
        for (var frame = 0; frame < 225; frame++)
        {
            var time = frame / 50d;
            var speed = time < .32 ? 4.2 * time / .32
                : 4.2 * Math.Exp(-(time - .32) / ScenarioTagPlanetOrbit.CoastTime);
            hum.Follow(speed);
            var size = pcm.Read(block, 0, block.Length);
            if (size < block.Length) Array.Clear(block, size, block.Length - size);
            sample.Write(block, 0, block.Length);
        }
    }

    [TestMethod]
    public void FastDragCoastsAndSlowOrOldGesturesDoNot()
    {
        var orbit = new ScenarioTagPlanetOrbit();
        orbit.SampleDrag(.16, .15, .035);
        orbit.Release(.025, wasDrag: true);
        var releaseSpeed = orbit.ThrowSpeed;
        var (yaw, pitch) = orbit.Advance(0, .4, .2);
        Assert.IsTrue(yaw > .25);
        Assert.IsTrue(pitch > .55);
        for (var index = 0; index < 13; index++)
            (yaw, pitch) = orbit.Advance(yaw, pitch, .1);
        Assert.AreEqual(releaseSpeed / Math.E, orbit.ThrowSpeed, 1e-8);
        for (var index = 0; index < 140; index++)
            (yaw, pitch) = orbit.Advance(yaw, pitch, .1);
        Assert.IsTrue(Math.Abs(pitch) < .02);
        var next = orbit.Advance(yaw, pitch, .1);
        Assert.AreEqual(.01, Math.IEEERemainder(next.Yaw - yaw, Math.Tau), .001);

        orbit.ResetThrow();
        orbit.SampleDrag(.01, 0, .15);
        orbit.Release(.04, wasDrag: true);
        Assert.AreEqual(.02, orbit.Advance(0, 0, .2).Yaw, 1e-8);
        orbit.SampleDrag(.16, .15, .035);
        orbit.Release(.25, wasDrag: true);
        Assert.AreEqual(.02, orbit.Advance(0, 0, .2).Yaw, 1e-8);
    }

    [TestMethod]
    public Task ManualPitchPassesThePoleAndReturnsWhileAutoRotationKeepsRunning() => Sta(() =>
    {
        var navigation = CreateNavigation("ru", true, ScenarioNavigationCatalog.Utilities);
        var cloud = navigation.TagCloud;
        var planet = cloud.Planet;
        var window = CreateWindow(navigation, 1460, 900, true);
        try
        {
            window.Show();
            Pump(125);
            var center = Center(planet);
            cloud.BeginPointer(center);
            cloud.MovePointer(new Point(center.X, center.Y + 120));
            Assert.AreEqual(.48 * 180 / Math.PI, planet.PitchDegrees, 1e-8);
            var end = new Point(center.X + 115, center.Y + 520);
            cloud.MovePointer(end);
            var displaced = planet.PitchDegrees;
            Assert.IsTrue(displaced > 100, "The manual vertical orbit should continue past the pole.");
            // Hold the final position briefly so this checks the spring rather than a vertical fling.
            Pump(155);
            cloud.EndPointer(end);
            if (!SystemParameters.ClientAreaAnimation) return;
            Pump(360);
            var early = planet.PitchDegrees;
            Assert.IsTrue(early > 50 && early < displaced);
            planet.ZoomBy(120);
            cloud.MovePointer(center);
            var frames = cloud.RenderedFrameCount;
            Pump(1350);
            Assert.IsTrue(cloud.RenderedFrameCount > frames);
            Assert.IsTrue(planet.PitchDegrees > 3 && planet.PitchDegrees < early);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task GrowingTheCatalogMakesTheWholeSphereDenser() => Sta(() =>
    {
        var catalog = ScenarioNavigationCatalog.CloudTags.ToArray();
        var expanded = catalog.Concat(catalog.Take(92).Select(tag => tag with { Id = tag.Id + "_test" })).ToArray();
        var localizer = new LocalizationService(); localizer.Load("ru");
        var original = new ScenarioTagPlanetTexture(catalog, localizer.T, true);
        var grown = new ScenarioTagPlanetTexture(expanded, localizer.T, true);
        Assert.AreEqual(expanded.Length, grown.Tags.Count);
        var (smallest, typical, largest) = NearestDistances(original);
        var (smallestGrown, typicalGrown, largestGrown) = NearestDistances(grown);
        Assert.IsTrue(largest / smallest < 1.30);
        Assert.IsTrue(largestGrown / smallestGrown < 1.30);
        Assert.IsTrue(typicalGrown < typical);
    });

    [TestMethod]
    [DataRow("ru", 1460, 900, true, "ru-dark")]
    [DataRow("en", 1460, 900, false, "en-light")]
    [DataRow("ru", 660, 820, true, "ru-narrow")]
    public Task AllTagsFitAndTheViewportResolvesVisibleSurfaces(
        string language, int width, int height, bool dark, string sample) => Sta(() =>
    {
        var navigation = CreateNavigation(language, dark, ScenarioNavigationCatalog.Utilities);
        var cloud = navigation.TagCloud;
        var planet = cloud.Planet;
        cloud.SetManualPause(true);
        var window = CreateWindow(navigation, width, height, dark);
        try
        {
            window.Show();
            Pump(120);
            var shadow = planet.GroundShadow;
            var shadowOrigin = shadow.TranslatePoint(new Point(), planet.View);
            var shadowCenter = new Point(shadowOrigin.X + shadow.ActualWidth / 2,
                shadowOrigin.Y + shadow.ActualHeight / 2);
            var sphereRadius = planet.View.ActualWidth / ((OrthographicCamera)planet.View.Camera).Width;
            Assert.AreEqual(Visibility.Visible, shadow.Visibility);
            Assert.IsFalse(shadow.IsHitTestVisible);
            Assert.IsTrue(shadowOrigin.Y > Center(planet).Y + sphereRadius);
            Assert.IsTrue(shadowCenter.X > Center(planet).X);
            Assert.IsTrue(shadowOrigin.Y + shadow.ActualHeight <= planet.View.ActualHeight);
            Assert.IsNull(planet.Hit(shadowCenter));
            Assert.AreEqual(ScenarioNavigationCatalog.CloudTags.Count, planet.Tags.Count);
            Assert.IsFalse(LogicalDescendants(cloud).Any(element => element is Button or ComboBox or TextBlock));
            Assert.IsTrue(planet.Tags.Any(tag => tag.Area.Top < ScenarioTagPlanetTexture.Height * .08));
            Assert.IsTrue(planet.Tags.Any(tag => tag.Area.Bottom > ScenarioTagPlanetTexture.Height * .92));
            for (var index = 0; index < planet.Tags.Count; index++)
            {
                var tag = planet.Tags[index];
                Assert.AreNotEqual(tag.Entry.TitleKey, tag.Title);
                foreach (var prior in planet.Tags.Take(index))
                {
                    for (var wrap = -1; wrap <= 1; wrap++)
                    {
                        var copy = prior.Area;
                        copy.Offset(wrap * ScenarioTagPlanetTexture.Width, 0);
                        var overlap = Rect.Intersect(copy, tag.Area);
                        Assert.IsTrue(overlap.IsEmpty || overlap.Width == 0 || overlap.Height == 0);
                    }
                }
            }
            Capture(window, sample + "-overview");

            cloud.CenterPlanetTag(ScenarioNavigationCatalog.GetTag("video_editor"), 2.15);
            Assert.IsTrue(planet.IsZoomed);
            Assert.AreEqual(Visibility.Collapsed, shadow.Visibility);
            Assert.AreEqual("video_editor", planet.Hit(Center(planet))?.Entry.Id);
            var split = (Grid)cloud.Parent;
            if (width > 850)
            {
                var scenarios = split.Children.OfType<ScrollViewer>().Single();
                Assert.AreEqual(2, Grid.GetColumnSpan(cloud));
                Assert.IsTrue(Panel.GetZIndex(scenarios) > Panel.GetZIndex(cloud));
                var centerInSplit = planet.View.TranslatePoint(Center(planet), split);
                var zoomedRadius = planet.View.ActualWidth / ((OrthographicCamera)planet.View.Camera).Width;
                Assert.IsTrue(centerInSplit.X > split.ActualWidth / 2);
                Assert.IsTrue(centerInSplit.X - zoomedRadius < scenarios.ActualWidth);
                var firstCard = LogicalDescendants(scenarios).OfType<Button>().First(button =>
                    AutomationProperties.GetAutomationId(button).StartsWith("Navigation."));
                var cardPoint = firstCard.TranslatePoint(new Point(firstCard.ActualWidth * .85, firstCard.ActualHeight / 2), split);
                DependencyObject? hit = split.InputHitTest(cardPoint) as DependencyObject;
                while (hit is not null && hit != firstCard) hit = VisualTreeHelper.GetParent(hit);
                Assert.AreSame(firstCard, hit);
            }
            else
            {
                Assert.AreEqual(1, Grid.GetColumnSpan(cloud));
                Assert.AreEqual(1, Grid.GetRow(cloud));
            }
            Capture(window, sample + "-close-up");
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task DragAndZoomPreserveRealTagClicksAndTheCanonicalReturnPath() => Sta(() =>
    {
        var navigation = CreateNavigation("ru", true, ScenarioNavigationCatalog.Analysis);
        var cloud = navigation.TagCloud;
        var planet = cloud.Planet;
        cloud.SetManualPause(true);
        var window = CreateWindow(navigation, 1460, 900, true);
        var requests = new List<string>();
        navigation.ScenarioRequested += requests.Add;
        try
        {
            window.Show();
            Pump(120);
            var tag = ScenarioNavigationCatalog.GetTag("video_editor");
            cloud.CenterPlanetTag(tag, 1);
            var target = Center(planet);
            Assert.AreEqual(tag.Id, planet.Hit(target)?.Entry.Id);
            cloud.BeginPointer(target);
            var dragEnd = new Point(target.X + 115, target.Y + 12);
            cloud.MovePointer(dragEnd);
            cloud.EndPointer(dragEnd);
            Assert.AreNotEqual(tag.Id, planet.Hit(target)?.Entry.Id);
            Assert.AreEqual(0, window.OwnedWindows.Count);
            Capture(window, "ru-dark-rotated");

            planet.ZoomBy(120);
            Assert.IsTrue(planet.IsZoomed);
            planet.ZoomBy(-120);
            Assert.IsFalse(planet.IsZoomed);
            cloud.CenterPlanetTag(tag, 2.15);

            cloud.BeginPointer(target); cloud.MovePointer(new Point(target.X + 40, target.Y));
            cloud.MovePointer(target); cloud.EndPointer(target);
            Assert.AreEqual(0, window.OwnedWindows.Count);
            planet.ShowOverview();
            var empty = new Point(1, 1);
            Assert.IsNull(planet.Hit(empty));
            cloud.BeginPointer(empty); cloud.EndPointer(empty);
            Assert.AreEqual(0, window.OwnedWindows.Count);
            cloud.CenterPlanetTag(tag, 2.15);

            string? dialogTitle = null;
            using (var watch = VisitDialog(window, dialog =>
            {
                dialogTitle = dialog.Title;
                Capture(dialog, "ru-dark-description");
                var open = LogicalDescendants(dialog).OfType<Button>()
                    .Single(button => AutomationProperties.GetAutomationId(button) == "Cloud.Description.Go");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }))
            {
                cloud.BeginPointer(target);
                cloud.EndPointer(target);
            }
            var localizer = new LocalizationService(); localizer.Load("ru");
            Assert.AreEqual(localizer.T(ScenarioNavigationCatalog.GetTag("video_editor").TitleKey), dialogTitle);
            CollectionAssert.AreEqual(new[] { ScenarioNavigationCatalog.VideoEditor }, requests);
            Assert.IsTrue(navigation.ReturnFromScenario());
            Assert.AreEqual(ScenarioNavigationCatalog.Analysis, navigation.SelectedDirectionId);
            Pump(120);

            var surface = (Grid)planet.View.Parent;
            var source = PresentationSource.FromVisual(surface)!;
            surface.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                source, 0, System.Windows.Input.Key.Right) { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
            Assert.AreEqual(localizer.T(ScenarioNavigationCatalog.CloudTags[0].TitleKey), AutomationProperties.GetName(surface));
            dialogTitle = null;
            using (var watch = VisitDialog(window, dialog =>
            {
                dialogTitle = dialog.Title;
                dialog.Close();
            }))
            {
                var key = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                    source, 0, System.Windows.Input.Key.Enter)
                    { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent };
                surface.RaiseEvent(key);
            }
            Assert.AreEqual(localizer.T(ScenarioNavigationCatalog.CloudTags[0].TitleKey), dialogTitle);
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task ProductionPlanetPausesAndResumesWithTheWindow() => Sta(() =>
    {
        var navigation = CreateNavigation("ru", true, ScenarioNavigationCatalog.Utilities);
        var cloud = navigation.TagCloud;
        var window = CreateWindow(navigation, 1460, 900, true);
        var timing = new List<object>();
        try
        {
            window.Show();
            Pump(200);
            Assert.AreEqual(SystemParameters.ClientAreaAnimation, cloud.IsRenderingActive);
            Measure("rotating", 1900);
            cloud.SetManualPause(true);
            Measure("paused", 1900);
            cloud.SetManualPause(false);
            Measure("dragging", 1200, drag: true);
            window.WindowState = WindowState.Minimized;
            Pump(120);
            Measure("minimized", 500);
            window.WindowState = WindowState.Normal;
            Pump(140);
            Assert.AreEqual(SystemParameters.ClientAreaAnimation, cloud.IsRenderingActive);
            window.Hide();
            Pump(120);
            Measure("hidden", 500);
            window.Show();
            Pump(120);
            navigation.ShowHome();
            Assert.IsFalse(cloud.IsRenderingActive);
        }
        finally { window.Close(); }
        if (CaptureDirectory() is { } output)
            File.WriteAllText(Path.Combine(output, "integrated-measurements.json"),
                JsonSerializer.Serialize(new { GraphicsTier = RenderCapability.Tier >> 16,
                    SystemParameters.ClientAreaAnimation, Measurements = timing }, new JsonSerializerOptions { WriteIndented = true }));

        void Measure(string name, int duration, bool drag = false)
        {
            using var process = Process.GetCurrentProcess();
            var elapsed = Stopwatch.StartNew();
            var before = process.TotalProcessorTime;
            var frames = cloud.RenderedFrameCount;
            var sampleCount = 0;
            if (drag)
            {
                var center = Center(cloud.Planet);
                cloud.BeginPointer(center);
                for (var index = 1; elapsed.ElapsedMilliseconds < duration; index++)
                {
                    cloud.MovePointer(new Point(center.X + 120 * Math.Sin(index * .12), center.Y));
                    Pump(16);
                    sampleCount++;
                }
                cloud.EndPointer(center);
                cloud.MovePointer(new Point(-1, -1));
            }
            else Pump(duration);
            process.Refresh();
            var count = cloud.RenderedFrameCount - frames;
            if (name is "paused" or "hidden" or "minimized") Assert.AreEqual(0L, count, name);
            if (name == "rotating" && SystemParameters.ClientAreaAnimation) Assert.IsTrue(count > 0);
            timing.Add(new { Stage = name, Milliseconds = elapsed.ElapsedMilliseconds,
                CpuMilliseconds = (process.TotalProcessorTime - before).TotalMilliseconds,
                PrivateMemoryBytes = process.PrivateMemorySize64, Frames = count, DragSamples = sampleCount });
        }
    });

    private static ScenarioNavigationControl CreateNavigation(string language, bool dark, string direction)
    {
        var navigation = Create(language, 1, dark);
        navigation.SelectDirection(direction);
        return navigation;
    }

    private static Window CreateWindow(ScenarioNavigationControl navigation, int width, int height, bool dark)
    {
        var window = new Window
        {
            Content = navigation, Width = width, Height = height, Left = -2500, Top = 30,
            ShowInTaskbar = false, ShowActivated = false,
            Background = new SolidColorBrush(dark ? Color.FromRgb(18, 24, 38) : Color.FromRgb(240, 244, 249))
        };
        foreach (var key in navigation.Resources.Keys)
            window.Resources[key] = navigation.Resources[key];
        window.Resources["SecondaryButtonBackgroundBrush"] =
            new SolidColorBrush(dark ? Color.FromRgb(17, 24, 39) : Color.FromRgb(248, 248, 248));
        return window;
    }

    private static Point Center(ScenarioTagPlanet planet) => planet.ProjectionCenter;

    private static (double Min, double Median, double Max) NearestDistances(ScenarioTagPlanetTexture texture)
    {
        var points = texture.Tags.Select(tag =>
        {
            var latitude = Math.PI * (tag.Area.Top + tag.Area.Height / 2) / ScenarioTagPlanetTexture.Height;
            var longitude = 2 * Math.PI * (tag.Area.Left + tag.Area.Width / 2) / ScenarioTagPlanetTexture.Width;
            return (X: Math.Sin(latitude) * Math.Cos(longitude), Y: Math.Cos(latitude),
                Z: Math.Sin(latitude) * Math.Sin(longitude));
        }).ToArray();
        var distances = points.Select(point => points.Where(other => point != other)
            .Min(other => Math.Acos(Math.Clamp(point.X * other.X + point.Y * other.Y + point.Z * other.Z, -1, 1))))
            .Order().ToArray();
        return (distances[0], distances[distances.Length / 2], distances[^1]);
    }

    private static IDisposable VisitDialog(Window owner, Action<Window> action)
    {
        var work = owner.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () =>
        {
            if (owner.OwnedWindows.OfType<ScenarioTagDescriptionWindow>().SingleOrDefault() is not { } dialog) return;
            try { action(dialog); }
            finally { if (dialog.IsVisible) dialog.Close(); }
        });
        return new CancelPendingDialogVisit(work);
    }

    private sealed class CancelPendingDialogVisit(DispatcherOperation work) : IDisposable
    {
        public void Dispose()
        {
            if (work.Status == DispatcherOperationStatus.Pending) work.Abort();
            else work.Task.GetAwaiter().GetResult();
        }
    }

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static string? CaptureDirectory()
    {
        if (Environment.GetEnvironmentVariable("LOPATA_TAG_PLANET_CAPTURE") is not { Length: > 0 } path) return null;
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Capture(Window window, string name)
    {
        if (CaptureDirectory() is not { } output) return;
        window.UpdateLayout();
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),
            (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(output, name + ".png"));
        encoder.Save(stream);
    }
}
