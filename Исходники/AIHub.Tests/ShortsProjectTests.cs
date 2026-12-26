using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.Shorts;
using Button = System.Windows.Controls.Button;
using DataGrid = System.Windows.Controls.DataGrid;
using ListBox = System.Windows.Controls.ListBox;

namespace AIHub.Tests;

[TestClass]
public sealed class ShortsProjectTests
{
    [TestMethod]
    [DataRow(111111)]
    [DataRow(426135)]
    [DataRow(666666)]
    public async Task SpinsPersistAndIdenticalNumbersRemainIndependent(int number)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var isolated = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var store = new ShortsProjects(files.File("shorts"));
        var project = store.New();
        var output = files.File("Мой мем.mp4");
        var draft = new ShortsDraft(Seconds: 17, Prompt: "Открывает коробку и говорит «Опять носки!»",
            OutputPath: output, ProjectId: project.Id);
        var first = await ShortsJob.SpinAsync(draft, files.Root, 2, default, roll: number);
        var restored = ShortsJob.Load(first.Id);
        Assert.AreEqual(number, restored.Roll);
        Assert.AreEqual((1080, 1920), (restored.OutputWidth, restored.OutputHeight));
        Assert.AreEqual(11, restored.Description!.Settings.Steps);
        Assert.IsTrue(restored.Description.Items.All(item => item.Seed == number));
        Assert.AreEqual(17d, restored.Description.Items.Sum(item => item.Seconds), .00001);
        Assert.AreEqual(first.Description!.Run.Id, restored.Description.Run.Id);
        project = store.Record(project, draft, first.Id, first.CreatedUtc);
        File.WriteAllText(output, "previous export");
        var next = ShortsRoulette.AvailableOutput(output);
        Assert.AreNotEqual(output, next);
        var second = await ShortsJob.SpinAsync(draft with { OutputPath = next }, files.Root, 2, default, roll: number);
        Assert.AreNotEqual(first.Id, second.Id);
        Assert.AreNotEqual(first.Description.Run.Id, second.Description!.Run.Id);
        Assert.AreEqual("previous export", File.ReadAllText(output));
        store.Record(project, draft, second.Id, second.CreatedUtc);
        var steps = store.Load(project.Id).Steps;
        Assert.AreEqual(2, steps.Length);
        Assert.IsTrue(steps.All(step => step.Snapshot.Prompt == draft.Prompt && ShortsJob.Load(step.JobId).Roll == number));
        Assert.IsTrue(Enumerable.Range(0, 100).All(_ => ShortsRoulette.Valid(ShortsRoulette.Throw())));
        Assert.IsFalse(ShortsRoulette.Valid(123457));
        Assert.IsFalse(ShortsRoulette.Valid(12345));
    }

    [TestMethod]
    [DataRow(24, 15, true, 15, 1)]
    [DataRow(24, 10, true, 10, 1)]
    [DataRow(24, 15, false, 5, 1)]
    [DataRow(24, 17, true, 5, 2)]
    [DataRow(8, 15, true, 5, 2)]
    [DataRow(0, 15, true, 5, 2)]
    public async Task ShortSpokenShotPersistsOnlyOnCapableDevices(int gib, int seconds, bool spoken, int pass, int items)
    {
        using var files = new VideoPreparationTests.TestFiles();
        using var isolated = ManagedWorkStorage.Use(new ManagedWorkStorage(files.File("profile"), () => new()));
        var draft = new ShortsDraft(Seconds: seconds, Prompt: spoken ? "Девушка говорит «Опять носки!»" : "На коробке написано «Носки».",
            OutputPath: files.File("Подарок.mp4"));
        var memory = (long)gib << 30;
        var job = await ShortsJob.SpinAsync(draft, files.Root, 2, default, roll: 426135, videoBytes: memory);
        foreach (var snapshot in new[] { job, ShortsJob.Load(job.Id) })
        {
            var description = snapshot.Description!;
            Assert.AreEqual((double)pass, (double)description.Settings.ClipSeconds);
            Assert.AreEqual(items, description.Items.Length);
            Assert.AreEqual(spoken ? 1 : 0, description.Items.Count(item => item.Prompt.Contains("<d>")));
            Assert.AreEqual((double)seconds, description.Items.Sum(item => item.Seconds), .00001);
        }
        Assert.IsFalse(ShortsDirection.SingleSpokenShot(draft with { FromSong = true }, memory));
    }

    [TestMethod]
    public void LegacyDraftAndItsLastJobAreImportedOnce()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ShortsProjects(files.File("shorts"));
        var id = Guid.NewGuid().ToString("N");
        var draft = new ShortsDraft(true, 179, Song: files.File("song.wav"), Start: 31.68,
            References: [new(files.File("reference.png"), "Singer")], JobId: id, OutputPath: files.File("finished.mp4"),
            ExcerptFrames: 900, FadeEnding: true);
        store.WriteDraft(draft);
        var migrated = store.SaveWorkspace(store.Restore(store.LoadDraft()), draft);
        // A stale active pointer following a successful project write must not create a duplicate.
        var reopened = store.Restore(draft);
        Assert.AreEqual(migrated.Id, reopened.Id);
        Assert.HasCount(1, store.List());
        Assert.AreEqual(id, reopened.Steps.Single().JobId);
        Assert.AreEqual(draft.Start, reopened.Workspace.Start);
        Assert.AreEqual(draft.ExcerptFrames, reopened.Workspace.ExcerptFrames);
        Assert.AreEqual(draft.References![0], reopened.Workspace.References![0]);
        Assert.AreEqual(draft.OutputPath, reopened.Workspace.OutputPath);
        Assert.IsTrue(reopened.Workspace.FadeEnding);
    }

    [TestMethod]
    public void LegacyDraftWithoutJobImportsOnceAndNewDraftStaysTemporaryAcrossRestart()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ShortsProjects(files.File("shorts"));
        var legacy = new ShortsDraft(Prompt: "Unsubmitted legacy draft");
        var project = store.SaveWorkspace(store.Restore(legacy), legacy);
        Assert.AreEqual(project.Id, store.Restore(legacy).Id);

        var temporary = store.New(new(Prompt: "New draft"));
        store.WriteDraft(temporary.Workspace);
        var reopened = store.Restore(store.LoadDraft());
        Assert.AreEqual(temporary.Id, reopened.Id);
        Assert.AreEqual(temporary.Workspace.Prompt, reopened.Workspace.Prompt);
        Assert.IsFalse(reopened.Persistent);
        Assert.HasCount(1, store.List());
    }

    [TestMethod]
    public void RequestHistoryIsOwnedByProjectAndRetryKeepsOriginalSnapshot()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ShortsProjects(files.File("shorts"));
        var first = store.New(new(Prompt: "First draft"));
        var second = store.New(new(Prompt: "Second draft"));
        var job = Guid.NewGuid().ToString("N");
        Assert.IsEmpty(store.List());

        var submitted = store.Record(first, first.Workspace, job, DateTimeOffset.Now);
        var retried = store.Record(submitted, submitted.Workspace with { OutputPath = files.File("new.mp4") }, job, DateTimeOffset.Now);
        var manual = store.SaveWorkspace(second, second.Workspace, manual: true);
        store.Rename(manual, " Ручной проект ");
        store.WriteDraft(manual.Workspace);

        Assert.HasCount(2, store.List());
        Assert.AreEqual("Ручной проект", store.Restore(store.LoadDraft()).Name);
        Assert.IsTrue(store.Load(manual.Id).Manual);
        Assert.IsFalse(retried.Manual);
        Assert.AreEqual("First draft", retried.Steps.Single().Snapshot.Prompt);
        Assert.IsNull(retried.Steps.Single().Snapshot.OutputPath);
        Assert.AreEqual(files.File("new.mp4"), retried.Workspace.OutputPath);
        Assert.AreEqual(first.Id, store.FindOwner(first.Id, job)?.Id);
        Assert.IsNull(store.FindOwner(second.Id, job));
        Assert.IsEmpty(store.Load(second.Id).Steps);
    }

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task SwitchingFromOldSongFillsOnlyAnEmptyDescription(string language) => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ShortsProjects(files.File("shorts"));
        var loc = new LocalizationService();
        loc.Load(language);
        var song = store.New(new(FromSong: true));
        store.WriteDraft(song.Workspace);
        var page = new ShortsControl(loc.T, projects: store);
        T Find<T>(string id) where T : FrameworkElement => ScenarioNavigationTests.LogicalDescendants(page)
            .OfType<T>().Single(x => AutomationProperties.GetAutomationId(x) == "Shorts." + id);
        var mode = Find<System.Windows.Controls.ComboBox>("Mode");
        var prompt = Find<System.Windows.Controls.TextBox>("Prompt");
        var host = new Window { Content = page, ShowActivated = false, ShowInTaskbar = false, Left = -9000 };
        try
        {
            host.Show();
            host.UpdateLayout();
            Assert.AreEqual(1, mode.SelectedIndex);
            Assert.AreEqual("", prompt.Text);
            mode.SelectedIndex = 0;
            host.UpdateLayout();
            Assert.IsTrue(SpellCheck.GetIsEnabled(prompt));
            Assert.AreEqual(language, prompt.Language.GetEquivalentCulture().TwoLetterISOLanguageName);
            var example = loc.T("Shorts.PromptExample");
            Assert.AreEqual(example, prompt.Text);
            prompt.Text = "Мой текст";
            mode.SelectedIndex = 1;
            mode.SelectedIndex = 0;
            Assert.AreEqual("Мой текст", prompt.Text);
            prompt.CaretIndex = prompt.Text.Length;
            var button = Find<Button>("InsertExample");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual("Мой текст" + Environment.NewLine + example, prompt.Text);
            Assert.AreEqual(example, prompt.SelectedText);
            Assert.IsTrue(prompt.Undo());
            Assert.AreEqual("Мой текст", prompt.Text);
            prompt.Text = "";
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(example, prompt.Text);
        }
        finally { host.Close(); }
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task EditableExampleOnlyFillsANewWorkspace(string language) => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ShortsProjects(files.File("shorts"));
        var localization = new LocalizationService();
        localization.Load(language);
        System.Windows.Controls.TextBox Prompt(ShortsControl page) =>
            ScenarioNavigationTests.LogicalDescendants(page).OfType<System.Windows.Controls.TextBox>()
                .Single(c => AutomationProperties.GetAutomationId(c) == "Shorts.Prompt");
        var first = new ShortsControl(localization.T, projects: store);
        var text = Prompt(first);
        Assert.AreEqual(localization.T("Shorts.PromptExample"), text.Text);
        Assert.DoesNotContain("<d>", text.Text);
        Assert.Contains(language == "ru" ? "(Сюрприз)" : "(Surprise)", text.Text);
        Assert.Contains(language == "ru" ? "«Опять носки?!»" : "“Socks again?!”", text.Text);
        Assert.IsFalse(text.IsReadOnly);
        var parent = (StackPanel)text.Parent;
        var hint = (TextBlock)parent.Children[parent.Children.IndexOf(text) + 1];
        Assert.AreEqual("Shorts.PromptHint", AutomationProperties.GetAutomationId(hint));
        Assert.Contains(language == "ru" ? "(в круглых скобках)" : "(in parentheses)", hint.Text);
        Assert.Contains(language == "ru" ? "«в кавычках»" : "“in quotes”", hint.Text);
        Assert.DoesNotContain("(S1)", hint.Text);
        Assert.AreEqual(hint.Text, AutomationProperties.GetHelpText(text));
        text.Text = "";
        first.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.AreEqual("", Prompt(new ShortsControl(localization.T, projects: store)).Text);
        var restored = new ShortsControl(localization.T, new(Prompt: "Моя сцена"), store);
        Assert.AreEqual("Моя сцена", Prompt(restored).Text);
    });

    [TestMethod]
    public Task UnchangedTextEventKeepsTheCurrentJobLinked() => ScenarioNavigationTests.Sta(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new ShortsProjects(files.File("shorts"));
        var draft = new ShortsDraft(Prompt: "A saved prompt", OutputPath: files.File("output.mp4"));
        var id = Guid.NewGuid().ToString("N");
        var project = store.Record(store.New(draft), draft, id, DateTimeOffset.Now);
        store.WriteDraft(project.Workspace);

        var localization = new LocalizationService();
        localization.Load("ru");
        var control = new ShortsControl(localization.T, projects: store);
        var prompt = ScenarioNavigationTests.LogicalDescendants(control).OfType<System.Windows.Controls.TextBox>()
            .Single(element => AutomationProperties.GetAutomationId(element) == "Shorts.Prompt");
        prompt.RaiseEvent(new TextChangedEventArgs(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, UndoAction.None));
        control.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        Assert.AreEqual(id, store.LoadDraft().JobId);
        Assert.AreEqual(id, store.Load(project.Id).Workspace.JobId);
    });

    [TestMethod]
    public Task ManagerSelectsProjectsAndOffersAttemptActions() => ScenarioNavigationTests.Sta(() =>
    {
        var id = Guid.NewGuid().ToString("N");
        var project = new ScenarioProjectRow(id, "Проект", DateTimeOffset.Now, 1, false, true);
        var opened = "";
        var settingsRestored = false;
        var resultOpened = false;
        var manager = new ScenarioProjectsWindow(new("Shorts.Projects", key => key, () => false,
            () => project, () => [project], () => { }, () => { }, requested => opened = requested, _ => { },
            History: requested =>
            {
                Assert.AreEqual(id, requested);
                return [new("Confirmed result", () => resultOpened = true, () => settingsRestored = true)];
            }));
        try
        {
            var controls = ScenarioNavigationTests.LogicalDescendants(manager).ToArray();
            var table = controls.OfType<DataGrid>().Single(t => AutomationProperties.GetAutomationId(t) == "Shorts.Projects.Automatic");
            Assert.HasCount(1, table.Items);
            table.SelectedIndex = 0;
            Assert.HasCount(1, controls.OfType<ListBox>().Single(b => AutomationProperties.GetAutomationId(b) == "Shorts.Projects.History").Items);
            Click("Open"); Click("OpenResult"); Click("RestoreSettings");
            Assert.AreEqual(id, opened);
            Assert.IsTrue(resultOpened);
            Assert.IsTrue(settingsRestored);

            void Click(string key)
            {
                var button = controls.OfType<Button>().Single(b => AutomationProperties.GetAutomationId(b) == "Shorts.Projects." + key);
                Assert.IsTrue(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
        }
        finally { manager.Close(); }
    });
}
