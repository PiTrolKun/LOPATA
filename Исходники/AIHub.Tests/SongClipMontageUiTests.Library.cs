using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task FailedWriterCanLeaveAndFinishWithoutDeletingAnIncompleteDraft(string language) => OnUi(async () =>
    {
        using var fixture = new Fixture(language);
        var script = await ReferenceScript(fixture.Store);
        var version = script.State!.Selected!;
        version.Complete = false;
        version.Scenes.RemoveRange(2, 2);
        version.BasePlan = version.BasePlan! with { Shots = version.BasePlan.Shots[..2] };
        script.Save();
        var file = fixture.Store.Resolve(script.Attempt.ProjectId, "screenwriter/script.json");
        var before = await File.ReadAllBytesAsync(file);
        var controller = new BackgroundOperationController(new BackgroundOperationStore(fixture.File("operation.json")));
        ApplicationBackgroundOperations.Current = controller;
        var pending = new BackgroundOperationState
        {
            Kind = SongClipScreenwriter.Kind, Project = script.Attempt.ProjectId, Title = "Writer",
            Input = JsonSerializer.SerializeToElement(new SongClipScriptJob(script.Attempt, version.Id, version.Model))
        };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => controller.RunAsync<int>(pending,
            _ => throw new InvalidDataException(SongClipMontageProtocol.InvalidReply), () => Task.CompletedTask, CancellationToken.None));

        var editor = new SongClipScreenwriterControl(script, version.Model, fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask, () => language == "ru");
        var host = Host(editor, true, 1100, 800);
        host.ShowActivated = false;
        host.Left = host.Top = -12000;
        host.Show();
        try
        {
            Flush(host);
            Assert.IsTrue(Find<RadioButton>(editor, "Screenwriter.Model." + ManagedModelCatalog.LetItOutArtifactId).IsEnabled);
            Assert.IsTrue(Find<Button>(editor, "Screenwriter.Pause").IsEnabled);
            Assert.IsFalse(Find<Button>(editor, "Screenwriter.Start").IsEnabled);
            Assert.IsTrue(await editor.PrepareToLeaveAsync());
            Assert.IsTrue(controller.FindOperations(pending.Kind, pending.Project!).Single().UserPaused);
            Assert.IsFalse(controller.BlocksNewWork);
            var finish = Find<Button>(editor, "Screenwriter.Finish");
            Assert.IsTrue(finish.IsVisible && finish.IsEnabled);
            finish.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (var i = 0; i < 100 && editor.Busy; ++i) await Task.Delay(10);
            Assert.IsEmpty(controller.FindOperations(pending.Kind, pending.Project!));
            var resume = Find<Button>(editor, "Screenwriter.Regenerate");
            Assert.IsTrue(resume.IsEnabled);
            Assert.AreEqual(string.Format(fixture.Localize.T("SongClip.Screenwriter.ResumeFrom"), 3), resume.Content);
            CollectionAssert.AreEqual(before, await File.ReadAllBytesAsync(file));
        }
        finally { host.Close(); }
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task RejectedDraftExplainsAllFiveProblemsAndRestartsAtFirstMissingScene(string language) => OnUi(() =>
    {
        using var fixture = new Fixture(language);
        string T(string key) => fixture.Localize.T("SongClip.Screenwriter." + key);
        foreach (var (key, marker, expected) in new[] {
            ("MissingPerformer", "", "2"), ("HiddenPerformer", "", "2"), ("UnlinkedPicture", "<Subject 2>", "2, 4"),
            ("UnknownPicture", "<Subject 9>", "<Subject 9>"), ("InvalidPortrayal", "<Subject 2.3>", "<Subject 2.3>") })
        {
            var issue = new SongClipReferenceIssue(key, 35, "2", marker) { Mentioned = [2, 4], Available = [1, 2, 3, 4], Performers = [2] };
            var message = SongClipScreenwriterControl.RejectedScene(issue, 32, T);
            foreach (var number in new[] { "35", "32", "33", expected }) Assert.Contains(number, message);
            Assert.DoesNotContain("SongClip.", message);
            Assert.DoesNotContain(T("DraftInvalid"), message);
        }
        return Task.CompletedTask;
    });

    [TestMethod]
    public Task BrowseOnlyLibraryAllowsExportAndGuardsEveryMutatingAction() => OnUi(async () =>
    {
        using var fixture = new Fixture("ru");
        var project = SongClipProject.CreateDraft();
        project.Song = "attachments/song.wav";
        project.Name = "Сохранённый проект";
        fixture.Store.Save(project);
        var file = fixture.Store.Resolve(project.Id, "project.json");
        var prior = await File.ReadAllBytesAsync(file);
        var owner = Host(new Grid(), false, 1000, 750);
        owner.Resources["StepBadgeBrush"] = Brushes.AliceBlue;
        owner.ShowActivated = false;
        owner.Left = -12000; owner.Top = -12000;
        owner.Show();
        var changed = false;
        var library = new SongClipLibraryWindow(owner, fixture.Store, fixture.Localize.T, project.Id, "", 1,
            (_, _) => changed = true, _ => changed = true, browseOnly: true) { ShowActivated = false };
        try
        {
            library.Show();
            for (var i = 0; i < 150 && (library.Loading.IsVisible || library.Cards.Items.Count == 0); ++i) await Task.Delay(20);
            library.Query.Text = "сохранённый";
            Flush(library);
            var card = (SongClipLibraryCard)library.Cards.Items[0];
            Assert.IsTrue(LibraryAction(library.Cards, card.ShareId).IsEnabled);
            foreach (var button in new[] { library.ImportButton, library.OpenButton, LibraryAction(library.Cards, card.PinId),
                LibraryAction(library.Cards, card.RemoveId) })
            {
                Assert.IsFalse(button.IsEnabled);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            Assert.IsNull(library.SelectedId);
            Assert.IsFalse(changed);
            CollectionAssert.AreEqual(prior, await File.ReadAllBytesAsync(file));
        }
        finally { library.Close(); owner.Close(); }
    });

    [TestMethod]
    [DataRow("ru", true)]
    [DataRow("en", false)]
    public Task ProjectLibraryFiltersPinsAndRestoresWithoutEditingSong(string language, bool dark) => OnUi(async () =>
    {
        using var fixture = new Fixture(language);
        string[] names = ["Июнь • Последний дубль", "Северное сияние", "По дороге к морю", "The City Lights"];
        for (int i = 0; i < 13; i++)
        {
            var p = SongClipProject.CreateDraft();
            p.Name = i < 4 ? names[i] : "Тест " + i;
            p.Song = "attachments/song.wav";
            p.Pinned = i == 0;
            p.Hidden = i == 12;
            if (i is 0 or 1 or 3)
                p.Results.Add(new(Guid.NewGuid().ToString("N"), "clip.mp4", "h3_music_context", 124, DateTimeOffset.UtcNow)
                {
                    GeneratedWith = i == 3 ? null : "0.11.17-dev",
                    Mode = SongClipDeno.Mode,
                    UltraProfile = "RV91C",
                    OutputResolution = 2160,
                    ExportedUtc = i == 0 ? DateTimeOffset.UtcNow : null
                });
            p.UpdatedUtc = DateTimeOffset.UtcNow.AddHours(-i);
            SongClipStore.Atomic(Path.Combine(fixture.Store.Folder(p.Id), "project.json"), p);
        }
        var owner = Host(new Grid(), dark, 1000, 750);
        owner.Resources["StepBadgeBrush"] = dark ? new SolidColorBrush(Color.FromRgb(32, 54, 91)) : Brushes.AliceBlue;
        owner.ShowActivated = false;
        owner.Left = -12000; owner.Top = -12000;
        owner.Show();
        var library = new SongClipLibraryWindow(owner, fixture.Store, fixture.Localize.T, "", "", 1,
            (_, _) => { }, _ => true)
        { ShowActivated = false, Width = dark ? 970 : 750 };
        try
        {
            library.Show();
            for (int i = 0; i < 150 && (library.Loading.IsVisible || library.Cards.Items.Count == 0); ++i)
                await Task.Delay(20);
            Flush(library);
            Assert.AreEqual(12, library.Cards.Items.Count, library.Notice.Text);
            var first = (SongClipLibraryCard)library.Cards.Items[0];
            Assert.AreEqual(names[0], first.Name);
            Assert.IsNotNull(first.Footprint);
            Assert.AreEqual(ClipLibraryStatus.Completed, first.Entry.Status);
            Assert.AreEqual(dark ? "Экспорт в той версии не фиксировался" : "That version did not record exports",
                ((SongClipLibraryCard)library.Cards.Items[3]).Note);
            Assert.IsNotNull(library.Cards.Background);
            var pin = LibraryAction(library.Cards, first.PinId);
            Assert.IsTrue(pin.IsEnabled);
            Assert.IsNotNull(((System.Windows.Shapes.Path)pin.Content).Stroke);
            var share = LibraryAction(library.Cards, first.ShareId);
            Assert.IsNotNull(((System.Windows.Shapes.Path)share.Content).Stroke);
            Assert.IsTrue(((System.Windows.Shapes.Path)share.Content).ActualWidth > 10);
            Assert.IsNotNull(((System.Windows.Shapes.Path)LibraryAction(library.Cards, first.RemoveId).Content).Stroke);
            var folder = Environment.GetEnvironmentVariable("LOPATA_SONG_LIBRARY_EVIDENCE");
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
                var view = (Grid)library.Content;
                var image = new RenderTargetBitmap((int)library.ActualWidth, (int)library.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(view);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(image));
                using var output = File.Create(Path.Combine(folder, $"library-{language}.png"));
                encoder.Save(output);
            }
            pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.IsFalse(fixture.Store.Load(first.Project.Id).Pinned);
            library.Scope.SelectedIndex = 1;
            Assert.AreEqual(0, library.Cards.Items.Count);
            library.Scope.SelectedIndex = 0;
            library.Query.Text = "ИЮНЬ";
            Assert.AreEqual(1, library.Cards.Items.Count);
            library.Query.Clear();
            library.StateFilter.SelectedIndex = (int)ClipLibraryStatus.Ready + 1;
            Assert.AreEqual(2, library.Cards.Items.Count);
            library.StateFilter.SelectedIndex = 0;
            library.Scope.SelectedIndex = 2;
            Flush(library);
            Assert.AreEqual(1, library.Cards.Items.Count);
            var hidden = (SongClipLibraryCard)library.Cards.Items[0];
            LibraryAction(library.Cards, hidden.RemoveId).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(13, fixture.Store.List().Count);
            Assert.IsFalse(fixture.Store.Load(hidden.Project.Id).Hidden);
        }
        finally { library.Close(); owner.Close(); }
    });

    [TestMethod]
    public Task ProjectLibraryConfirmsFreshFilesAfterPinAndKeepsExports() => OnUi(async () =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        var export = Path.Combine(fixture.Store.Folder(project.Id), "export.mp4");
        File.WriteAllText(export, "external copy");
        var owner = Host(new Grid(), true, 1000, 750);
        owner.Left = -12000; owner.Top = -12000; owner.Show();
        bool removed = false;
        var library = new SongClipLibraryWindow(owner, fixture.Store, fixture.Localize.T, "", "", 1,
            (_, deleted) => removed = deleted, _ => true) { ShowActivated = false };
        try
        {
            library.Show();
            for (int i = 0; i < 180 && (library.Loading.IsVisible || library.Cards.Items.Count == 0); ++i)
                await Task.Delay(20);
            Flush(library);
            var card = (SongClipLibraryCard)library.Cards.Items[0];
            LibraryAction(library.Cards, card.PinId).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Flush(library);
            Assert.IsTrue(fixture.Store.Load(project.Id).Pinned);
            LibraryAction(library.Cards, card.RemoveId).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 180 && library.OwnedWindows.Count == 0; ++i) await Task.Delay(20);
            Assert.AreEqual(1, library.OwnedWindows.Count, library.Notice.Text);
            var confirm = library.OwnedWindows[0];
            Flush(confirm);
            var hide = LibraryAction(confirm, "SongClip.Library.Hide");
            var erase = LibraryAction(confirm, "SongClip.Library.Delete");
            Assert.IsTrue(hide.IsEnabled);
            Assert.IsFalse(erase.IsDefault);
            Assert.IsTrue(File.Exists(export));
            erase.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 180 && !removed; ++i) await Task.Delay(20);
            Assert.IsTrue(removed, library.Notice.Text);
            Assert.AreEqual(0, fixture.Store.List().Count);
            Assert.AreEqual("external copy", File.ReadAllText(export));
        }
        finally { library.Close(); owner.Close(); }
    });

    private static Button LibraryAction(DependencyObject root, string id)
    {
        static IEnumerable<Button> Buttons(DependencyObject item)
        {
            if (item is Button button) yield return button;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++)
                foreach (var next in Buttons(VisualTreeHelper.GetChild(item, i))) yield return next;
        }
        return Buttons(root).Single(button => AutomationProperties.GetAutomationId(button) == id);
    }
}
