using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Controls.ProfessionalImages;
using AIHub.Controls.ThrowingGames;
using AIHub.Services;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
public sealed class ThrowingGamesStartTests
{
    [STATestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CreationCardChecksComponentsThenSavesAndReopensAProject(bool auditEnabled)
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var results = fixture.File("results");
        Directory.CreateDirectory(results);
        var storage = new ManagedWorkStorage(fixture.File("profile"), () => new() { Locations = [new() { Path = results }] });
        var auditDirectory = fixture.File("audit");
        using var audit = ComponentAudit.UseTestStore(auditDirectory, enabled: auditEnabled);
        const string author = "Автор черновика";
        var localizer = new LocalizationService();
        localizer.Load("ru");
        var navigation = new ScenarioNavigationControl();
        navigation.Configure(localizer.T);
        var openedHome = 0;
        navigation.ScenarioRequested += id =>
        {
            Assert.AreEqual(ScenarioNavigationCatalog.ThrowingGames, id);
            navigation.ShowThrowingGamesPreparation(() => openedHome++, () => author, new ThrowingGameProjects(storage));
        };

        navigation.SelectDirection(ScenarioNavigationCatalog.Creation);
        Assert.AreEqual(ScenarioNavigationCatalog.GameCreation, ScenarioNavigationCatalog.Get(ScenarioNavigationCatalog.ThrowingGames).ParentId);
        Click(Find<Button>(navigation, "Navigation.throwing_games"));
        var preparation = (ProfessionalImagePreparationControl)navigation.Content;
        Assert.AreEqual("ThrowingGames.Preparation.Page", AutomationProperties.GetAutomationId(preparation));
        var enter = Find<Button>(preparation, "ThrowingGames.Preparation.Continue");
        Assert.IsTrue(enter.IsEnabled);
        Assert.IsTrue(ScenarioNavigationTests.LogicalDescendants(preparation).OfType<TextBlock>()
            .Any(text => text.Text == localizer.T("ThrowingGames.Preparation.Hint")));
        Assert.IsFalse(ScenarioNavigationTests.LogicalDescendants(preparation).OfType<FrameworkElement>()
            .Any(item => AutomationProperties.GetAutomationId(item).StartsWith("ThrowingGames.Preparation.State.", StringComparison.Ordinal)));
        Assert.AreEqual(Visibility.Collapsed, Find<Button>(preparation, "ThrowingGames.Preparation.Check").Visibility);

        preparation.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.IsTrue(enter.IsEnabled);
        Assert.IsFalse(Directory.Exists(Path.Combine(auditDirectory, "receipts")));
        Click(enter);
        var start = (ThrowingGamesStartControl)navigation.Content;
        Assert.AreEqual("Создание лопатомёта", AutomationProperties.GetName(start));
        Assert.IsTrue(Find<Button>(start, "ThrowingGames.Start.TryDemo").IsEnabled);
        Assert.IsTrue(Find<Button>(start, "ThrowingGames.Start.OpenExample").IsEnabled);
        Assert.IsFalse(Find<Button>(start, "ThrowingGames.Start.ContinueProject").IsEnabled);
        Click(Find<Button>(start, "ThrowingGames.Start.NewProject"));
        Assert.IsEmpty(Directory.EnumerateFiles(results, "*", SearchOption.AllDirectories).ToArray());
        var field = Find<TextBox>(start, "ThrowingGames.Start.ProjectName");
        var create = Find<Button>(start, "ThrowingGames.Start.CreateProject");
        field.Text = "нельзя / для имени файла";
        Assert.IsFalse(create.IsEnabled);
        field.Clear();
        Assert.IsTrue(create.IsEnabled);
        Click(create);
        Assert.AreEqual("ThrowingGames.Project", AutomationProperties.GetAutomationId((DependencyObject)navigation.Content));

        var path = Directory.EnumerateFiles(results, "*", SearchOption.AllDirectories).Single();
        StringAssert.Matches(Path.GetFileName(path), new Regex(@"^\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2} - 001\.LOPATAGUN$"));
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var data = document.RootElement;
        var id = data.GetProperty("id").GetString();
        var title = data.GetProperty("title").GetString();
        Assert.AreEqual(Path.GetFileName(Path.GetDirectoryName(path)), id);
        Assert.AreEqual(Path.GetFileNameWithoutExtension(path), title);
        Assert.AreEqual(1, data.GetProperty("schema").GetInt32());
        Assert.AreEqual(1L, data.GetProperty("automaticNumber").GetInt64());
        Assert.IsEmpty(data.GetProperty("scene").EnumerateObject().ToArray());
        var provenance = data.GetProperty("provenance");
        Assert.AreEqual("LOPATA", provenance.GetProperty("program").GetString());
        Assert.AreEqual(ApplicationBuildVersion.Value, provenance.GetProperty("programVersion").GetString());
        Assert.AreEqual(author, provenance.GetProperty("author").GetString());
        Assert.AreNotEqual(default, provenance.GetProperty("createdUtc").GetDateTimeOffset());
        Assert.AreEqual(0, provenance.GetProperty("models").GetArrayLength());

        Click(Find<Button>((ThrowingGamesProjectControl)navigation.Content, "ThrowingGames.Project.Back"));
        start = (ThrowingGamesStartControl)navigation.Content;
        var resume = Find<Button>(start, "ThrowingGames.Start.ContinueProject");
        Assert.IsTrue(resume.IsEnabled);
        Click(resume);
        var chooser = (ThrowingGamesProjectControl)navigation.Content;
        var list = Find<ListBox>(chooser, "ThrowingGames.Projects.List");
        var open = Find<Button>(chooser, "ThrowingGames.Projects.Open");
        Assert.AreEqual(1, list.Items.Count);
        Assert.AreEqual(id, ((ListBoxItem)list.Items[0]).Tag);
        Assert.IsFalse(open.IsEnabled);
        list.SelectedIndex = 0;
        Assert.IsTrue(open.IsEnabled);
        Click(open);
        var reopened = (ThrowingGamesProjectControl)navigation.Content;
        Assert.AreEqual("ThrowingGames.Project", AutomationProperties.GetAutomationId(reopened));
        Assert.AreEqual(title, AutomationProperties.GetName(reopened));
        Click(Find<Button>(reopened, "ThrowingGames.Project.Home"));
        Assert.AreEqual(1, openedHome);
        Assert.IsTrue(navigation.IsHome);
    }

    [TestMethod]
    public void AutomaticNumberContinuesAcrossDraftStoreInstancesAndManualNamesArePreserved()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var profile = fixture.File("profile");
        var storage = new ManagedWorkStorage(profile, () => new());
        var first = new ThrowingGameProjects(storage).Create(null);
        var store = new ThrowingGameProjects(storage);
        var named = store.Create("Ночная сцена");
        var next = store.Create(" ");

        StringAssert.EndsWith(first.Title, " - 001");
        StringAssert.EndsWith(next.Title, " - 002");
        Assert.AreEqual("Ночная сцена", named.Title);
        Assert.IsTrue(File.Exists(Path.Combine(profile, "ThrowingGames", "Projects", named.Id, "Ночная сцена.LOPATAGUN")));
        var loaded = store.Load(named.Id);
        Assert.AreEqual(named.Id, loaded.Id);
        Assert.AreEqual(named.Title, loaded.Title);
        Assert.AreEqual(named.CreatedUtc, loaded.CreatedUtc);
    }

    [STATestMethod]
    public void BackFromPreparationReturnsToCreationAndIgnoresItsOldContinueButton()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(fixture.File("profile"), () => new());
        var navigation = new ScenarioNavigationControl();
        navigation.ScenarioRequested += _ => navigation.ShowThrowingGamesPreparation(() => { }, () => null, new(storage));
        navigation.SelectDirection(ScenarioNavigationCatalog.Creation);
        Click(Find<Button>(navigation, "Navigation.throwing_games"));
        var preparation = (ProfessionalImagePreparationControl)navigation.Content;
        preparation.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        var enter = Find<Button>(preparation, "ThrowingGames.Preparation.Continue");
        Assert.IsTrue(enter.IsEnabled);

        Assert.IsTrue(navigation.GoBack());
        Click(enter);
        Assert.IsFalse(navigation.IsThrowingGames);
        Assert.AreEqual(ScenarioNavigationCatalog.Creation, navigation.SelectedDirectionId);
        Assert.IsNotNull(Find<Button>(navigation, "Navigation.throwing_games"));
    }

    [STATestMethod]
    public void OptionalComponentsCanBeCheckedAndPreparedWithoutBlockingEntry()
    {
        using var fixture = new VideoPreparationTests.TestFiles();
        var storage = new ManagedWorkStorage(fixture.File("profile"), () => new());
        var navigation = new ScenarioNavigationControl();
        var localizer = new LocalizationService();
        localizer.Load("ru");
        navigation.Configure(localizer.T);
        var checkedCount = 0;
        var installed = false;
        var item = new AIHub.Services.ProfessionalImages.ProfessionalImagePreparationItem(
            "example-terrain", "Test terrain", "ThrowingGames.Preparation.TerrainUse",
            (download, _, _) =>
            {
                checkedCount++;
                installed |= download;
                return Task.FromResult(installed
                    ? AIHub.Services.ProfessionalImages.ProfessionalImagePreparationState.Ready
                    : AIHub.Services.ProfessionalImages.ProfessionalImagePreparationState.Missing);
            });

        navigation.ShowThrowingGamesPreparation(() => { }, () => null, new(storage), requirements: [item]);
        var preparation = (ProfessionalImagePreparationControl)navigation.Content;
        preparation.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
        Assert.AreEqual(0, checkedCount);
        var enter = Find<Button>(preparation, "ThrowingGames.Preparation.Continue");
        Assert.IsTrue(enter.IsEnabled);

        preparation.CheckAsync().GetAwaiter().GetResult();
        var state = Find<TextBlock>(preparation, "ThrowingGames.Preparation.State.example-terrain");
        Assert.AreEqual(localizer.T("ProfessionalImage.Preparation.Missing"), state.Text);
        Assert.IsTrue(enter.IsEnabled);
        var download = Find<Button>(preparation, "ThrowingGames.Preparation.Download.example-terrain");
        Assert.IsTrue(download.IsEnabled);
        Click(download);
        Assert.IsTrue(installed);
        Assert.AreEqual(localizer.T("ProfessionalImage.Preparation.Ready"), state.Text);
        Assert.AreEqual(Visibility.Collapsed, download.Visibility);
        Click(enter);
        Assert.IsInstanceOfType<ThrowingGamesStartControl>(navigation.Content);
    }

    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
            .Single(item => AutomationProperties.GetAutomationId(item) == id);

    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
}
