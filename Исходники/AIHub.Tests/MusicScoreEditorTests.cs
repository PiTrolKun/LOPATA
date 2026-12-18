using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicScoreEditorTests
{
    [TestMethod]
    public Task FlashSecondSaveFromBlankEditsTheFirstVersionWithoutReselecting() =>
        WithEditor(async (scores, window) =>
        {
            var editor = Find<TextBox>(window, "Abc");
            var save = Find<Button>(window, "SaveVersion");
            void Save() => save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, save));

            editor.Text = MusicScoreTests.Abc;
            await ChangeAsync(scores, Save, () => scores.State.Versions.Length == 1);
            var first = scores.State.Versions.Single();
            Assert.AreEqual("import", first.Origin);
            Assert.AreEqual(first.Id, scores.State.Selected.Single());

            var edited = MusicScoreTests.Abc.Replace("Q:1/4=120", "Q:1/4=100");
            editor.Text = edited;
            await ChangeAsync(scores, Save, () => scores.State.Versions.Length == 2);
            var second = scores.State.Versions.Single(v => v.Id != first.Id);
            Assert.AreEqual("edited", second.Origin);
            Assert.AreEqual(first.Id, second.Parent);
            Assert.AreEqual(second.Id, scores.State.Selected.Single());
            Assert.AreEqual(edited, second.Abc);
            Assert.AreEqual(MusicScoreTests.Abc, scores.State.Versions.Single(v => v.Id == first.Id).Abc);
        });

    [TestMethod]
    public Task FlashReturningToVersionShowsItsLatestAutosavedDraft() =>
        WithEditor(async (scores, window) =>
        {
            var editor = Find<TextBox>(window, "Abc");
            var list = Find<ListBox>(window, "List");
            var first = await scores.AddAsync(MusicScoreTests.Abc, "import");
            var second = await scores.AddAsync(MusicScoreTests.Abc.Replace("Q:1/4=120", "Q:1/4=100"), "import");
            void SelectOnly(string id)
            {
                list.UnselectAll();
                list.SelectedItem = list.Items.Cast<MusicScoreVersion>().Single(v => v.Id == id);
                Assert.AreEqual(id, scores.State.Selected.Single());
            }

            SelectOnly(first.Id);
            Assert.AreEqual(first.Abc, editor.Text);
            var draft = first.Abc.Replace("Q:1/4=120", "Q:1/4=90");
            MusicScoreVersion First() => scores.State.Versions.Single(v => v.Id == first.Id);
            await ChangeAsync(scores, () => editor.Text = draft, () => First().Draft == draft);
            SelectOnly(second.Id);
            Assert.AreEqual(second.Abc, editor.Text);
            SelectOnly(first.Id);
            Assert.AreEqual(first.Abc, First().Abc);
            Assert.AreEqual(draft, First().Draft);
            Assert.AreEqual(draft, editor.Text);
        });

    // Autosave runs on a WPF DispatcherTimer. Pump this window's dispatcher throughout the test.
    private static Task WithEditor(Func<MusicScoreController, MusicScoreWindow, Task> test) =>
        ScenarioNavigationTests.Sta(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            var previous = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            try
            {
                var frame = new DispatcherFrame();
                var task = RunEditorAsync(test);
                _ = task.ContinueWith(_ => dispatcher.BeginInvoke(new Action(() => frame.Continue = false)), TaskScheduler.Default);
                Dispatcher.PushFrame(frame);
                task.GetAwaiter().GetResult();
            }
            finally { SynchronizationContext.SetSynchronizationContext(previous); }
        });

    private static async Task RunEditorAsync(Func<MusicScoreController, MusicScoreWindow, Task> test)
    {
        using var files = new MusicProjectTests.Files();
        using var storage = ManagedWorkStorage.Use(new ManagedWorkStorage(files.Root, () => new()));
        using var audit = ComponentAudit.UseTestStore(Path.Combine(files.Root, "audit"));
        using var view = new MusicWorkspaceControl(new MusicProjects(Path.Combine(files.Root, "projects")),
            new MusicGenerationJobs(Path.Combine(files.Root, "jobs")), new(Path.Combine(files.Root, "output.json")),
            coverStore: new MusicCoverStore(Path.Combine(files.Root, "covers")));
        view.Generation.ConfigureVariation(MusicFlashCatalog.Variation, MusicFlashCatalog.Defaults());
        view.Editor.Lyrics = "[Verse]\nHello\n[Chorus]\nWorld";
        view.Projects.RememberDefaults();
        var window = new MusicScoreWindow(view.Scores, key => key);
        try { window.SelectTab(1); await test(view.Scores, window); }
        finally { window.Close(); }
    }

    private static T Find<T>(MusicScoreWindow window, string name) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(window).OfType<T>()
            .Single(control => AutomationProperties.GetAutomationId(control) == "Music.Score." + name);

    private static async Task ChangeAsync(MusicScoreController scores, Action change, Func<bool> ready)
    {
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Changed() { if (ready()) completed.TrySetResult(); }
        scores.Changed += Changed;
        try
        {
            change();
            await completed.Task.WaitAsync(TimeSpan.FromSeconds(20));
        }
        finally { scores.Changed -= Changed; }
    }
}
