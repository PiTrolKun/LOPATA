using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGameStartScreenTests
{
    [STATestMethod]
    public void StartScreenKeepsOriginalWorldArtAndStoresAnIndependentLogoCopy()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var original = files.File("world.png");
        var logo = files.File("logo.png");
        WriteImage(original, 48, 24);
        WriteImage(logo, 30, 30);
        var project = store.SaveWorld(store.Create("Start scene"), new(ThrowingGamePerspective.Top), original);
        var initial = store.LoadStartScreen(project.Id);
        Assert.IsTrue(initial.LockProportions);
        Assert.IsNull(initial.Frame);
        Assert.IsNull(initial.Logo);
        Assert.IsTrue(initial.Links.All(link => link is null));
        var frame = new ThrowingGameStartFrame(-.15, .12, 1.2, .54);
        var expected = store.ChangeStartScreen(project.Id, value => value with
        {
            Frame = frame,
            LockProportions = false,
            Links = [null, "https://example.com/team", null, null, null, null]
        }, logo);
        File.Delete(logo);

        var visuals = ThrowingGameStartMenu.ReadVisuals(store, store.Load(project.Id));
        Assert.IsFalse(visuals.Failed);
        Assert.AreEqual(frame, visuals.Settings.Frame);
        Assert.AreEqual(expected.Logo, visuals.Settings.Logo);
        Assert.IsFalse(visuals.Settings.LockProportions);
        CollectionAssert.AreEqual(expected.Links, visuals.Settings.Links);
        Assert.AreEqual(2d, visuals.Background!.Width / visuals.Background.Height, .01);
        Assert.AreEqual(1d, visuals.Logo!.Width / visuals.Logo.Height, .01);
        var menu = new ThrowingGameStartMenu(key => key, visuals.Background);
        menu.Update(visuals.Settings, visuals.Logo);
        var telegram = Find<Button>(menu, "Link.Telegram")!;
        Assert.AreEqual("https://t.me/LOPATA_AI_Hub", System.Windows.Automation.AutomationProperties.GetHelpText(telegram));
        Assert.AreEqual("About.TelegramGroup", telegram.ToolTip);
        Assert.IsInstanceOfType<Canvas>(telegram.Content);
        Assert.IsNull(Find<Button>(menu, "AuthorLink.1"));
        Assert.IsNotNull(Find<Button>(menu, "AuthorLink.2"));
        Assert.IsNull(Find<Button>(menu, "AuthorLink.3"));
        Assert.ThrowsExactly<InvalidDataException>(() => store.ChangeStartScreen(project.Id,
            value => value with { Links = ["file:///C:/Windows", null, null, null, null, null] }));
        CollectionAssert.AreEqual(expected.Links, store.LoadStartScreen(project.Id).Links);
    }

    [TestMethod]
    public void RankingKeepsFixedLeadersAndPreservesEarlierNamesPerProject()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("First game");
        var second = store.Create("Second game");
        Assert.AreEqual(ThrowingGameRanking.WindowsName, store.LoadRanking(project.Id).Player);
        Assert.AreEqual("Первый", store.RenamePlayer(project.Id, " Первый ").Player);
        store.RecordGameScore(project.Id, "Первый", 10);
        store.RenamePlayer(project.Id, "Новый");
        store.RecordGameScore(project.Id, "Новый", 1_000_000);
        store.RecordGameScore(project.Id, "Новый", 0);

        var ranking = store.LoadRanking(project.Id);
        Assert.AreEqual("Новый", ranking.Player);
        CollectionAssert.AreEqual(new ThrowingGameScore[]
        {
            new("ЛОПАТА", 999999), new("Кодекс", 999998), new("Кот из за угла", 666666),
            new("Новый", 1000000), new("Первый", 10), new("Новый", 0)
        }, ranking.OrderedScores.ToArray());
        Assert.IsEmpty(store.LoadRanking(second.Id).Scores);
        Assert.IsFalse(store.Load(project.Id).Scene.ContainsKey("ranking"));
    }

    [STATestMethod]
    public void StandaloneMenuUsesEditedPlayerAndSelectedSoundStateWhenStarting()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Start menu");
        (bool Muted, string Name)? launch = null;
        var window = new ThrowingGameStartWindow(key => key, store, project, (_, muted, name) =>
        {
            launch = (muted, name);
            return Task.FromResult<string?>(null);
        });
        _ = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
        try
        {
            Click("Ranking");
            Assert.IsNotNull(Find<Grid>(window, "RankingTable"));
            Click("EditName");
            Find<TextBox>(window, "NameInput")!.Text = "Игрок 1";
            Click("SaveName");
            Assert.AreEqual("Игрок 1", store.LoadRanking(project.Id).Player);
            Click("Back");
            Click("About");
            Assert.IsNotNull(Find<DockPanel>(window, "AboutPage"));
            Click("Back");
            Click("SoundOn");
            Click("Begin");
            Assert.AreEqual((true, "Игрок 1"), launch);
        }
        finally { window.Close(); }

        void Click(string suffix) => Find<Button>(window, suffix)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void HomeReturnsToMenuInSameWindowAndCancelsTheCurrentRun(bool sideView)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("One game window");
        var preparation = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var field = new ThrowingGamePlayField(token =>
        {
            preparation.TrySetResult(token);
            Task.Delay(Timeout.Infinite, token).GetAwaiter().GetResult();
            return default;
        }, (_, _, _, _) => throw new InvalidOperationException());
        var window = new ThrowingGameStartWindow(key => key, store, project, (host, muted, _) =>
        {
            var scene = new ThrowingGamePlayScene(new TestPlayback(), new(), field, new Point3D(),
                sideView ? (_, _) => new Point3D() : null);
            host.ShowPlay(new ThrowingGamePlayPage(key => key, scene, new(), host.ReturnToMenu, muted: muted));
            return Task.FromResult<string?>(null);
        })
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            Opacity = 0
        };
        var interop = new System.Windows.Interop.WindowInteropHelper(window);
        var handle = interop.EnsureHandle();
        try
        {
            window.Show();
            Find<Button>(window, "SoundOn")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Find<Button>(window, "Begin")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var game = ScenarioNavigationTests.LogicalDescendants(window).OfType<ThrowingGamePlayPage>().Single();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!preparation.Task.IsCompleted && DateTime.UtcNow < deadline)
                Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

            Assert.IsTrue(preparation.Task.IsCompleted);
            Assert.AreSame(window, Window.GetWindow(game));
            Assert.AreEqual(handle, interop.Handle);
            var home = ScenarioNavigationTests.LogicalDescendants(game).OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "ThrowingGames.Game.ReturnMenu");
            Assert.IsTrue(home.IsVisible);
            Assert.AreEqual(HorizontalAlignment.Left, home.HorizontalAlignment);
            Assert.AreEqual(VerticalAlignment.Bottom, home.VerticalAlignment);
            home.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsTrue(preparation.Task.Result.IsCancellationRequested);
            Assert.IsFalse(window.IsPlaying);
            Assert.IsNotNull(Find<Button>(window, "Begin"));
            Assert.AreEqual(handle, interop.Handle);

            Find<Button>(window, "Begin")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var nextRun = ScenarioNavigationTests.LogicalDescendants(window).OfType<ThrowingGamePlayPage>().Single();
            Assert.AreNotSame(game, nextRun);
            Assert.AreEqual(handle, interop.Handle);
        }
        finally { window.Close(); }
    }

    [STATestMethod]
    public void ReopenedEditorReusesTheGameWindowForItsProject()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var source = files.File("world.png");
        WriteImage(source, 48, 24);
        var project = store.SaveWorld(store.Create("Same project"), new(ThrowingGamePerspective.Top), source);
        store.RememberEditorStep(project, new("Audio", ThrowingGamePerspective.Top, true));

        var owner = new Window { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
        owner.Show();
        try
        {
            var existing = new ThrowingGameStartWindow(key => key, store, project, (_, _, _) => Task.FromResult<string?>(null))
            {
                Owner = owner, ShowActivated = false, ShowInTaskbar = false, Opacity = 0
            };
            existing.Show();
            var reopened = new ThrowingGamesProjectControl(key => key, () => { }, () => { }, project, store);
            owner.Content = reopened;
            reopened.RestoreEditorStepAsync().GetAwaiter().GetResult();
            var launch = ScenarioNavigationTests.LogicalDescendants(reopened).OfType<Button>().Single(button =>
                AutomationProperties.GetAutomationId(button) == "ThrowingGames.ProjectHub.Launch");
            launch.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreSame(existing, owner.OwnedWindows.OfType<ThrowingGameStartWindow>().Single());
        }
        finally { owner.Close(); }
    }

    [STATestMethod]
    public void ApplyingAuthorLinkEditsUpdatesThePreviewWithoutLosingAnExistingUrl()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ThrowingGameProjects(new ManagedWorkStorage(files.File("profile"), () => new()));
        var project = store.Create("Author links");
        const string url = "https://example.com/team";
        store.ChangeStartScreen(project.Id, value => value with { Links = [url, null, null, null, null, null] });
        var editor = new ThrowingGameStartEditor(key => key, store, project);
        var address = Find<TextBox>(editor, "EditLink.1")!;
        var label = Find<TextBox>(editor, "EditLinkLabel.1")!;
        var apply = Find<Button>(editor, "ApplyLink.1")!;

        Assert.AreEqual(url, address.Text);
        Assert.AreEqual("example.com", Caption(Find<Button>(editor, "AuthorLink.1")!));
        label.Text = "Моя команда";
        Assert.AreEqual("example.com", Caption(Find<Button>(editor, "AuthorLink.1")!));
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual("Моя команда", Caption(Find<Button>(editor, "AuthorLink.1")!));
        Assert.AreEqual(url, store.LoadStartScreen(project.Id).Links[0]);
        Assert.AreEqual("Моя команда", store.LoadStartScreen(project.Id).LinkLabels![0]);

        address.Text = "file:///C:/Windows";
        label.Text = "Не применится";
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.AreEqual("Моя команда", Caption(Find<Button>(editor, "AuthorLink.1")!));
        Assert.AreEqual(url, store.LoadStartScreen(project.Id).Links[0]);

        address.Text = string.Empty;
        label.Text = "Подпись без ссылки";
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.IsNull(Find<Button>(editor, "AuthorLink.1"));
        Assert.AreEqual("Подпись без ссылки", store.LoadStartScreen(project.Id).LinkLabels![0]);

        static string Caption(Button button) => ((TextBlock)button.Content).Text;
    }

    private sealed class TestPlayback : ThrowingGameCameraPlayback
    {
        internal override Viewport3D ProjectionViewport { get; } = new();
        internal override FrameworkElement Viewport { get; }
        internal override double ReleaseTime => 0;
        internal override double RigDuration => 1;

        internal TestPlayback() => Viewport = new Grid { Children = { ProjectionViewport } };
        internal override void EnableEditor(Action<ThrowingGameCameraPose> edited, Action refreshCards) { }
        internal override void SetEditable(bool editable) { }
        internal override void ShowCamera(ThrowingGameCameraPose pose) { }
        internal override void Idle() { }
        internal override void Render(ThrowingGameStandTrial trial, double elapsed, double sampleElapsed) { }
        internal override ThrowingGameCameraPose DefaultPose(ThrowingGameCameraStage stage, ThrowingGameStandTrial? trial) =>
            new(0, 0, 0, 0, 0, 1);
    }

    private static T? Find<T>(DependencyObject root, string suffix) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
            .SingleOrDefault(item => AutomationProperties.GetAutomationId(item) == "ThrowingGames.StartScreen." + suffix);

    private static void WriteImage(string path, int width, int height)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null,
            new byte[width * height * 4], width * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
}
