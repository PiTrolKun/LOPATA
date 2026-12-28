using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipLayoutTests
{
    private sealed class ObservationHost : IDisposable
    {
        private readonly VideoPreparationTests.TestFiles _files = new();
        private const BindingFlags Methods = BindingFlags.Instance | BindingFlags.NonPublic;
        private readonly SongClipStore _store;
        internal readonly SongClipControl Page;
        internal readonly Window Host;
        internal readonly SongClipAttempt Attempt;
        internal readonly string Placement;
        internal SongClipWatchWindow? Watch => Field<SongClipWatchWindow?>("_watch");
        internal SongClipFrameHistory Frames => Field<SongClipFrameHistory>("_frames");
        internal ObservationHost(string language, double scale)
        {
            _store = new(_files.File("watch-test"));
            Placement = _files.File("watch-placement.json");
            var lyrics = string.Join('\n', Enumerable.Range(1, 50).Select(i => $"[00:{i:00}.00] Scene {i} · Сцена {i}"));
            var project = new SongClipProject { Name = "Preview", Timings = lyrics, IntroEnabled = true, IntroAge18 = true,
                Model = H3MusicRunner.ModelId, NewDirection = true,
                Reference = "ref.jpg", References = [new("ref.jpg", "performer", "Test performer")],
                Settings = new() { Motion = new() { Mode = SongClipDeno.Mode }, Deno = SongClipUltra.Create("RG91", 3840, 2160) } };
            _store.Save(project);
            var localization = new LocalizationService(); localization.Load(language);
            Page = new SongClipControl(localization.T, _store);
            Page.OpenProject(project.Id);
            typeof(SongClipControl).GetField("_busy", Methods)!.SetValue(Page, true);
            Call("RefreshActions");
            Attempt = new("attempt", project.Id, "", project.Reference, "", "", lyrics, project.Settings, "", 1)
                { Model = project.Model, References = project.References, NewDirection = true };
            Host = CreateHost(Page, 1536, 816, scale, out _);
            Host.Show(); FlushLayout(Host);
        }

        internal T Field<T>(string name) => (T)typeof(SongClipControl).GetField(name, Methods)!.GetValue(Page)!;
        internal object? Call(string method, params object?[] args) =>
            typeof(SongClipControl).GetMethod(method, Methods)!.Invoke(Page, args);
        internal Action<SongClipPreviewFrame> Begin()
        {
            Call("ShowGenerationInputs", Attempt);
            return (Action<SongClipPreviewFrame>)Call("BeginLivePreview", Attempt)!;
        }
        internal void Tick() { Call("FlushLivePreview"); FlushLayout(Host); }
        internal void ChangeProject()
        {
            typeof(SongClipControl).GetField("_busy", Methods)!.SetValue(Page, false);
            typeof(SongClipControl).GetField("_generationAttempt", Methods)!.SetValue(Page, null);
            var next = new SongClipProject { Name = "Other" };
            _store.Save(next); Page.OpenProject(next.Id); FlushLayout(Host);
        }

        public void Dispose()
        {
            Watch?.Close();
            Host.Close();
            _files.Dispose();
        }
    }

    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint handle, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")]
    private static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")]
    private static extern nint MonitorFromWindow(nint hwnd, uint flags);

    [TestMethod, TestCategory("InstalledRuntime")]
    public Task MoveTestWorkspaceAcrossAttachedMonitors() => OnUi(() =>
    {
        if (Environment.GetEnvironmentVariable("LOPATA_SONGCLIP_MONITORS") != "1")
        {
            Assert.Inconclusive("Opt in to moving the isolated test workspace between local displays.");
            return;
        }
        var previous = SetThreadDpiAwarenessContext(-4);
        try
        {
            var displays = CaptureDisplayGeometry.Displays();
            Assert.IsGreaterThanOrEqualTo(2, displays.Count);
            using var ui = new ObservationHost("ru", 1.25);
            var send = ui.Begin();
            send(new(SongClipLivePreviewTests.TinyFrame(), SongClipPreviewKind.Deno, 4, 1, 1, 3) { Slot = new(4, 4, 5) });
            ui.Tick();
            var host = ui.Host;
            var hwnd = new WindowInteropHelper(host).Handle;
            var scroll = Find<ScrollViewer>(ui.Page, "WorkspaceScroll");
            foreach (var display in displays.Append(displays[0]))
            {
                host.WindowState = WindowState.Normal;
                FlushLayout(host);
                var b = display.Bounds;
                Assert.IsTrue(SetWindowPos(hwnd, 0, b.X + 20, b.Y + 20, 980, 600, 0x14));
                FlushLayout(host);
                host.WindowState = WindowState.Maximized;
                FlushLayout(host);
                Assert.AreEqual(display.Handle, MonitorFromWindow(hwnd, 0));
                var scale = VisualTreeHelper.GetDpi(host).DpiScaleX;
                Console.WriteLine($"{b.Width}×{b.Height} @ {scale:F2}, workspace {scroll.ViewportWidth} × {scroll.ViewportHeight}");
                WriteEvidence(host, ui.Page, scroll, "ru", b.Width, b.Height, scale, "monitor");
                Assert.AreEqual(0, scroll.ScrollableHeight, Tolerance);
                Assert.AreEqual(0, scroll.ScrollableWidth, Tolerance);
                Assert.AreEqual(Visibility.Collapsed, Find<Button>(ui.Page, "Components").Visibility);
                foreach (var action in Actions.Except(["Components"])) AssertFullyVisible(Find<Button>(ui.Page, action), ui.Page);
                AssertFullyVisible(Find<ProgressBar>(ui.Page, "Progress"), ui.Page);
                AssertFullyVisible(Find<Button>(ui.Page, "GenerationSettings"), ui.Page);
                AssertFullyVisible(Find<Button>(ui.Page, "Frame.0"), ui.Page);
                AssertFullyVisible(Find<SongClipTimingView>(ui.Page, "Timings.Follow"), ui.Page);
            }
        }
        finally { if (previous != 0) SetThreadDpiAwarenessContext(previous); }
    });

    [TestMethod, TestCategory("InstalledRuntime")]
    public Task LocalDenoPreviewStreamReachesTheWindowAndStrip() => OnUi(() =>
    {
        if (Environment.GetEnvironmentVariable("LOPATA_SONGCLIP_PREVIEW_STREAM") is not { Length: > 0 } source)
        {
            Assert.Inconclusive("An isolated Deno preview stream or recording is required.");
            return;
        }
        using var ui = new ObservationHost("ru", 1.25);
        var receive = SongClipLivePreview.ForWorker(ui.Begin(), [new(1, 0, 4)]);
        ui.Call("OpenWatch", ui.Placement);
        var watch = ui.Watch!;
        FlushLayout(watch);
        ui.Host.Hide();
        var started = System.Diagnostics.Stopwatch.StartNew();
        var count = 0;
        var done = false;
        using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file);
        var pending = "";
        while (!done && started.Elapsed.TotalSeconds < 195)
        {
            var text = pending + reader.ReadToEnd();
            var lines = text.Split('\n');
            pending = lines[^1];
            foreach (var line in lines[..^1])
            {
                if (line.StartsWith("@motion ") && line.Contains("\"kind\": \"complete\"")) done = true;
                if (!SongClipLivePreview.TryRead(line, receive)) continue;
                ui.Tick();
                Assert.AreEqual(++count, ui.Frames.Count);
                Assert.IsTrue(watch.IsVisible);
                Assert.IsNotNull(Find<Image>(watch, "Watch.Image").Source);
                Assert.IsFalse(watch.IsActive);
                Console.WriteLine($"Frame {count} after {started.Elapsed.TotalSeconds:F2}s");
            }
            if (!done) { FlushLayout(watch); Thread.Sleep(70); }
        }
        Assert.IsTrue(done);
        Assert.IsGreaterThan(0, count);
        var groups = Enumerable.Range(0, count).Select(i => ui.Frames[i]).GroupBy(x => (x.Scene, x.Pass));
        foreach (var pass in groups) CollectionAssert.AreEqual(Enumerable.Range(1, pass.First().Steps).ToArray(),
            pass.Select(x => x.Step).ToArray());
        ui.Host.Show(); ui.Tick();
        ui.Call("SelectFrame", 0); ui.Tick();
        AssertFullyVisible(Find<TextBox>(ui.Page, "Log"), ui.Page);
        WriteEvidence(ui.Host, ui.Page, Find<ScrollViewer>(ui.Page, "WorkspaceScroll"), "ru", 1536, 816, 1.25, "deno");
        ui.Call("EndLivePreview", "Done");
        Assert.IsTrue(Find<Button>(ui.Page, "Play").IsEnabled);
    }, 215);

    [TestMethod]
    [DataRow("ru", 1.25)]
    [DataRow("en", 1.4)]
    public Task HistoryAndLiveWindowFollowDifferentScenesAcrossResizes(string language, double scale) => OnUi(() =>
    {
        using var ui = new ObservationHost(language, scale);
        var page = ui.Page;
        var window = ui.Host;
        var jpeg = SongClipLivePreviewTests.TinyFrame();
        var run = Guid.NewGuid();
        SongClipPreviewFrame Frame(int scene, int step = 1) =>
            new(jpeg, SongClipPreviewKind.Deno, scene, 1, step, 1000) { Slot = new(scene, scene, scene + 1), RunId = run };
        var first = ui.Begin();
        ui.Call("OpenWatch", ui.Placement);
        var watch = ui.Watch!;
        FlushLayout(watch);
        Assert.IsTrue(watch.Topmost);
        Assert.IsNull(watch.Owner);
        Click(Find<Button>(watch, "Watch.Pin"));
        Assert.IsFalse(watch.Topmost);
        Click(Find<Button>(watch, "Watch.Lyrics"));
        first(Frame(4)); first(Frame(7)); ui.Tick();
        var lyricView = Find<SongClipTimingView>(page, "Timings.Follow");
        Assert.AreEqual(page.FindResource("InputBrush"), lyricView.Background);
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (lyricView.VerticalOffset == 0 && wait.ElapsedMilliseconds < 700)
        {
            Thread.Sleep(20);
            FlushLayout(window);
        }
        Assert.IsTrue(lyricView.VerticalOffset > 0, "The current line should scroll into view.");
        lyricView.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0, 120)
            { RoutedEvent = UIElement.PreviewMouseWheelEvent });
        lyricView.ScrollToHome(); ui.Tick();
        Assert.IsTrue(lyricView.Manual);
        Assert.IsTrue(Find<Button>(page, "Watch.Open").IsEnabled);
        Assert.IsFalse(Find<Button>(page, "Play").IsEnabled);
        Assert.AreEqual(2, ui.Frames.Count);
        Click(Find<Button>(page, "Frame.0")); ui.Tick();
        window.WindowState = WindowState.Minimized;
        window.Hide(); FlushLayout(watch);
        Assert.IsTrue(watch.IsVisible);
        first(Frame(8)); ui.Tick();
        Assert.Contains("Scene 8", Find<TextBlock>(watch, "Watch.Lines").Text);
        Assert.Contains("4", Find<TextBlock>(page, "LivePreview.Caption").Text);
        Assert.AreEqual(3, ui.Frames.Count);
        window.Show(); window.WindowState = WindowState.Normal;
        var scroll = Find<ScrollViewer>(page, "WorkspaceScroll");
        var timings = Find<SongClipTimingView>(page, "Timings.Follow");
        foreach (var (w, h) in new[] { (1536, 816), (860, 560), (1900, 980), (1280, 675), (1536, 816) })
        {
            window.Width = w; window.Height = h; FlushLayout(window);
            Assert.AreEqual(0, scroll.ScrollableWidth, Tolerance);
            Assert.Contains("4", Find<TextBlock>(page, "LivePreview.Caption").Text);
            var marked = timings.Document.Blocks.OfType<Paragraph>().Single(p => p.BorderBrush != Brushes.Transparent);
            Assert.Contains("Scene 4", new TextRange(marked.ContentStart, marked.ContentEnd).Text);
            if (w >= 1280)
            {
                WriteEvidence(window, page, scroll, language, w, h, scale, "observing");
                Assert.AreEqual(0, scroll.ScrollableHeight, Tolerance, $"Viewport at {w}×{h}");
                AssertFullyVisible(Find<TextBox>(page, "Log"), page);
                AssertFullyVisible(Find<ProgressBar>(page, "Progress"), page);
                AssertFullyVisible(Find<Button>(page, "Frame.0"), page);
                AssertFullyVisible(timings, page);
            }
        }
        Click(Find<Button>(watch, "Watch.Close")); ui.Tick();
        Assert.IsNull(ui.Watch);
        Assert.IsTrue(File.Exists(ui.Placement));
        Assert.Contains("4", Find<TextBlock>(page, "LivePreview.Caption").Text);
        ui.Call("OpenWatch", ui.Placement); FlushLayout(ui.Watch!);
        Click(Find<Button>(ui.Watch!, "Watch.Return")); ui.Tick();
        Assert.Contains("8", Find<TextBlock>(page, "LivePreview.Caption").Text);
        Assert.IsFalse(lyricView.Manual);
        Assert.IsTrue(lyricView.VerticalOffset > 0);
        for (var i = 2; i <= 1000; i++) first(Frame(8, i));
        ui.Tick();
        Assert.AreEqual(1002, ui.Frames.Count);
        Assert.IsTrue(VisualDescendants(Find<SongClipFrameStrip>(page, "Frames")).OfType<Image>().Count() < 30);
        AssertFullyVisible(Find<Button>(page, "Frame.1001"), page);
        Click(Find<Button>(page, "Frames.Earlier"));
        var held = VisualDescendants(Find<SongClipFrameStrip>(page, "Frames")).OfType<Button>().First(b => b.Tag is int);
        var index = held.Tag;
        first(Frame(9)); ui.Tick();
        Assert.AreEqual(index, held.Tag);
        Click(Find<Button>(page, "Watch.Follow"));
        AssertFullyVisible(Find<Button>(page, "Frame.1002"), page);
        ui.Call("EndLivePreview", "Paused"); ui.Tick();
        Assert.IsTrue(Find<Button>(page, "Play").IsEnabled);
        var resume = ui.Begin();
        first(Frame(11));
        resume(Frame(10)); ui.Tick();
        Assert.AreEqual(1004, ui.Frames.Count);
        ui.Call("EndLivePreview", "Done"); ui.Tick();
        Click(Find<Button>(page, "Frame.1003")); ui.Tick();
        Assert.IsFalse(Find<Button>(page, "Play").IsEnabled);
        Click(Find<Button>(page, "Watch.Follow")); ui.Tick();
        Assert.IsTrue(Find<Button>(page, "Play").IsEnabled);
        Assert.AreEqual(ui.Attempt.Timings, Find<TextBox>(page, "Timings").Text.Replace("\r", ""));
        ui.ChangeProject();
        Assert.IsFalse(Find<SongClipFrameStrip>(page, "Frames").IsVisible);
        Assert.IsFalse(Find<Image>(page, "LivePreview").IsVisible);
        Assert.IsFalse(Find<SongClipTimingView>(page, "Timings.Follow").IsVisible);
        page.OpenProject(ui.Attempt.ProjectId);
        typeof(SongClipControl).GetField("_busy", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(page, true);
        ui.Tick();
        Assert.IsTrue(Find<SongClipFrameStrip>(page, "Frames").IsVisible);
        Assert.AreEqual(1004, ui.Frames.Count);
    });
}
