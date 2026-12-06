using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services;
using Path = System.IO.Path;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class ScenarioFavoritesTests
{
    [TestMethod]
    public Task FavoritesKeepTheirDirectionAndOpenTheOriginalScenario() => ScenarioNavigationTests.Sta(() =>
    {
        using var profile = new TestProfile();
        var directions = new (string Direction, string Scenario)[]
        {
            (ScenarioNavigationCatalog.Creation, ScenarioNavigationCatalog.Literary),
            (ScenarioNavigationCatalog.Analysis, ScenarioNavigationCatalog.Images),
            (ScenarioNavigationCatalog.Experiments, ScenarioNavigationCatalog.LetItOut),
            (ScenarioNavigationCatalog.Utilities, ScenarioNavigationCatalog.SpeechAssets)
        };
        var control = profile.OpenNavigation("ru", dark: true);
        var opened = new List<string>();
        control.ScenarioRequested += opened.Add;

        foreach (var (direction, scenario) in directions)
        {
            control.SelectDirection(direction);
            var section = Find<StackPanel>(control, "Navigation.Favorites");
            Assert.AreSame(section, ((StackPanel)section.Parent).Children[0]);
            Assert.AreEqual("Избранное", ((TextBlock)section.Children[0]).Text);
            var original = Find<ToggleButton>(control, OriginalStar(scenario));
            Assert.AreEqual(false, original.IsChecked);
            Toggle(original);
            Assert.AreEqual(true, original.IsChecked);
            Assert.AreEqual(true, Find<ToggleButton>(section, FavoriteStar(scenario)).IsChecked);
            Assert.AreEqual(0, opened.Count);
        }
        CollectionAssert.AreEqual(directions.Select(item => item.Scenario).ToArray(), profile.Store.Load());

        // A fresh control and store instance read the local profile from disk.
        control = profile.OpenNavigation("en", dark: false);
        control.ScenarioRequested += opened.Add;
        foreach (var (direction, scenario) in directions)
        {
            control.SelectDirection(direction);
            var section = Find<StackPanel>(control, "Navigation.Favorites");
            Assert.AreEqual("Favorites", ((TextBlock)section.Children[0]).Text);
            var shortcut = ScenarioNavigationTests.LogicalDescendants(section).OfType<Button>().Single();
            Assert.AreEqual("Navigation.Favorites." + scenario, AutomationProperties.GetAutomationId(shortcut));
            shortcut.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.AreEqual(scenario, opened[^1]);
            section = Find<StackPanel>(control, "Navigation.Favorites");
            var star = Find<ToggleButton>(section, FavoriteStar(scenario));
            Toggle(star);
            Assert.AreEqual(false, Find<ToggleButton>(control, OriginalStar(scenario)).IsChecked);
            Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(section).OfType<Button>().Any());
        }
        CollectionAssert.AreEqual(directions.Select(item => item.Scenario).ToArray(), opened);
        Assert.AreEqual(0, profile.Store.Load().Length);

        control.ShowHome();
        control.NavigateFromTag(ScenarioNavigationCatalog.GetTag("scenario_favorites"));
        Assert.AreEqual(ScenarioNavigationCatalog.Utilities, control.SelectedDirectionId);
        Assert.AreEqual(directions.Length, opened.Count);
    });

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task StarsUseThemeForTheOutlineAndGoldForTheSelectedState(bool dark) => ScenarioNavigationTests.Sta(() =>
    {
        using var profile = new TestProfile();
        var control = profile.OpenNavigation("ru", dark);
        control.Background = dark ? new SolidColorBrush(Color.FromRgb(17, 24, 39)) : Brushes.WhiteSmoke;
        control.SelectDirection(ScenarioNavigationCatalog.Utilities);
        var scenario = ScenarioNavigationCatalog.SpeechAssets;
        var star = Find<ToggleButton>(control, OriginalStar(scenario));
        var window = new Window
        {
            Content = control, Width = 1440, Height = 760, Left = -2500,
            ShowInTaskbar = false, ShowActivated = false,
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize
        };
        try
        {
            window.Show();
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            var shape = (Shape)star.Template.FindName("Star", star);
            var expectedOutline = dark ? Colors.White : Colors.Black;
            Assert.AreEqual(expectedOutline, ((SolidColorBrush)shape.Stroke).Color);
            Assert.IsNull(shape.Fill);

            var point = star.TranslatePoint(new Point(star.ActualWidth / 2, star.ActualHeight / 2), window);
            var row = (Grid)star.Parent;
            var open = (Button)row.Children[0];
            var hit = window.InputHitTest(point) as DependencyObject;
            Assert.IsNotNull(hit, $"No hit at {point} in {window.ActualWidth}×{window.ActualHeight}.");
            Assert.IsTrue(ReferenceEquals(star, hit) || star.IsAncestorOf(hit));
            Assert.IsFalse(open.IsAncestorOf(star));
            Toggle(star);
            window.UpdateLayout();

            Assert.AreEqual(Color.FromRgb(249, 202, 75), ((SolidColorBrush)shape.Fill).Color);
            Assert.AreEqual("Убрать из избранного", ((ToolTip)star.ToolTip).Content);
            var other = Find<ToggleButton>(control, OriginalStar(ScenarioNavigationCatalog.MailHub));
            Assert.AreEqual("Добавить в избранное", ((ToolTip)other.ToolTip).Content);
            Assert.AreEqual(false, other.IsChecked);
            Capture(control, dark ? "favorites-dark" : "favorites-light");
        }
        finally { window.Close(); }
    });

    [TestMethod]
    public Task BlockedWriteKeepsThePreviousStarStateAndResumesOnRetry() => ScenarioNavigationTests.Sta(() =>
    {
        using var profile = new TestProfile();
        var store = profile.Store;
        store.SetFavorite("retired_scenario", true);
        var control = profile.OpenNavigation("en", dark: false);
        var results = new List<bool>();
        control.FavoritesSaveCompleted += results.Add;
        control.SelectDirection(ScenarioNavigationCatalog.Utilities);
        var scenario = ScenarioNavigationCatalog.MailHub;
        var star = Find<ToggleButton>(control, OriginalStar(scenario));
        using (File.Open(profile.FilePath + ".lock", FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Toggle(star);
        Assert.AreEqual(false, star.IsChecked);
        CollectionAssert.AreEqual(new[] { "retired_scenario" }, store.Load());

        Toggle(star);
        Assert.AreEqual(true, star.IsChecked);
        Find<ToggleButton>(control, FavoriteStar(scenario));
        CollectionAssert.AreEqual(new[] { false, true }, results);
        CollectionAssert.AreEqual(new[] { "retired_scenario", scenario }, store.Load());
    });

    private static string OriginalStar(string id) => "Navigation." + id + ".Favorite";
    private static string FavoriteStar(string id) => "Navigation.Favorites." + id + ".Favorite";

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
            .Single(element => AutomationProperties.GetAutomationId(element) == id);

    private static void Toggle(ToggleButton button) => ((IToggleProvider)new ToggleButtonAutomationPeer(button)).Toggle();

    private static void Capture(ScenarioNavigationControl control, string name)
    {
        if (Environment.GetEnvironmentVariable("LOPATA_SCENARIO_FAVORITES_CAPTURE") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(control.ActualWidth),
            (int)Math.Ceiling(control.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(control);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(Path.Combine(directory, name + ".png"));
        png.Save(stream);
    }

    private sealed class TestProfile : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("lopata-scenario-favorites-");
        internal string FilePath => Path.Combine(_directory.FullName, "scenario-favorites.json");
        internal ScenarioFavoritesStore Store => new(FilePath);

        internal ScenarioNavigationControl OpenNavigation(string language, bool dark)
        {
            var control = ScenarioNavigationTests.Create(language, 1, dark);
            control.ConfigureFavorites(Store);
            return control;
        }

        public void Dispose() => _directory.Delete(recursive: true);
    }
}
