using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    [DataRow(860d)]
    [DataRow(1340d)]
    public Task ScreenwriterActiveModelHeadingFitsOnOneLine(double width) => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var attempt = fixture.Control(fixture.Project()).SelectStartAttempt();
        foreach (var choice in SongClipScreenwriterChoice.All)
        {
            var editor = new SongClipScreenwriterControl(new(attempt, fixture.Store), choice.Id, fixture.Localize.T,
                _ => Task.FromResult(false), _ => Task.CompletedTask, () => true);
            var host = Host(editor, dark: true, width, 760);
            try
            {
                host.Show();
                Flush(host);
                var heading = Find<TextBlock>(editor, "Screenwriter.ActiveModel");
                var rect = heading.TransformToAncestor(editor).TransformBounds(new Rect(heading.RenderSize));
                Assert.AreEqual($"Активная модель {choice.Name}", heading.Text);
                Assert.IsTrue(heading.ActualHeight <= heading.FontSize * 1.5, choice.Name);
                Assert.IsTrue(rect.Right <= editor.ActualWidth + 1, choice.Name);
                if (width >= 1340) Assert.AreEqual(heading.ActualWidth, rect.Width, 0.5, choice.Name);
            }
            finally { host.Close(); }
        }
    });

    [TestMethod]
    [DataRow("ru", true)]
    [DataRow("en", false)]
    public Task ScreenwriterEditorThemesItsTreeAndOnlyOffersTranslationInRussian(string language, bool russian) => OnUi(() =>
    {
        using var fixture = new Fixture(language);
        var project = fixture.Project();
        var attempt = fixture.Control(project).SelectStartAttempt();
        var editor = new SongClipScreenwriterControl(new(attempt, fixture.Store), "executor", fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask, () => russian);
        var host = Host(editor, dark: true, 1340, 820);
        try
        {
            host.Show();
            Flush(host);
            Assert.AreEqual(russian ? Visibility.Visible : Visibility.Collapsed, Find<Button>(editor, "Screenwriter.Language").Visibility);
            var planner = SongClipScreenwriterChoice.All[0];
            var batch = JsonSerializer.Serialize(new { kind = "planner", stage = "SongClip.PlanningBatch", current = 6, total = 21, model = planner.Id });
            typeof(SongClipScreenwriterControl).GetMethod("Report", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(editor, [0d, batch]);
            var modelLog = Find<TextBox>(editor, "Screenwriter.ModelLog").Text;
            Assert.AreEqual(string.Format(fixture.Localize.T("SongClip.PlanningBatch"), 6, 21, planner.Name), modelLog.Trim());
            var thinking = Find<Button>(editor, "Screenwriter.Thinking");
            Assert.AreEqual(fixture.Localize.T("SongClip.Screenwriter.ThinkingOff"), thinking.ToolTip);
            var export = Find<Button>(editor, "Screenwriter.MarkdownExport");
            var import = Find<Button>(editor, "Screenwriter.MarkdownImport");
            var commands = (WrapPanel)LogicalTreeHelper.GetParent(thinking);
            Assert.AreSame(export, commands.Children[commands.Children.IndexOf(thinking) + 1]);
            Assert.AreSame(import, commands.Children[commands.Children.IndexOf(thinking) + 2]);
            Assert.AreEqual("↑", export.Content);
            Assert.AreEqual("↓", import.Content);
            Assert.AreEqual(fixture.Localize.T("SongClip.Screenwriter.MarkdownExport"), AutomationProperties.GetName(export));
            Assert.AreEqual(fixture.Localize.T("SongClip.Screenwriter.MarkdownImport"), AutomationProperties.GetName(import));
            Assert.IsFalse(export.IsEnabled);
            Assert.IsFalse(import.IsEnabled);
            var tree = Find<TreeView>(editor, "Screenwriter.Tree");
            Assert.AreEqual(((SolidColorBrush)host.Resources["PanelBrush"]).Color, ((SolidColorBrush)tree.Background).Color);
            var active = Find<TextBlock>(editor, "Screenwriter.ActiveModel");
            var color = ((SolidColorBrush)active.Foreground).Color;
            Assert.IsGreaterThan(color.G, color.R);
            Assert.IsGreaterThan(18, active.FontSize);
            var log = Find<TextBox>(editor, "Screenwriter.UserLog");
            var parent = (DockPanel)LogicalTreeHelper.GetParent(log);
            Assert.AreEqual(VerticalAlignment.Top, parent.VerticalAlignment);

            var notice = SongClipScreenwriterUi.Notice(host, "Title", fixture.Localize.T("SongClip.Screenwriter.Notice"), "Continue");
            var text = Find<TextBlock>(notice, "Screenwriter.NoticeText");
            Assert.AreEqual(TextWrapping.WrapWithOverflow, text.TextWrapping);
        }
        finally { host.Close(); }
    });

    [TestMethod]
    public Task ScreenwriterTranslationRetryOffersTheOtherModels() => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var host = Host(new Grid(), dark: true, 860, 760);
        host.Show();
        try
        {
            string T(string key) => fixture.Localize.T("SongClip.Screenwriter." + key);
            var failed = SongClipScreenwriterChoice.All[0];
            var names = Array.Empty<string>();
            var retryText = "";
            Exception? observed = null;
            _ = host.Dispatcher.InvokeAsync(() =>
            {
                var dialog = host.OwnedWindows.OfType<Window>().Single();
                try
                {
                    names = ScenarioNavigationTests.LogicalDescendants(dialog).OfType<RadioButton>().Select(AutomationProperties.GetName).ToArray();
                    retryText = Find<Button>(dialog, "Screenwriter.ConfirmModel").Content.ToString()!;
                    dialog.DialogResult = true;
                }
                catch (Exception error) { observed = error; dialog.Close(); }
            }, DispatcherPriority.ApplicationIdle);

            var choice = SongClipScreenwriterUi.PickModel(host, T, true,
                string.Format(T("TranslationRetryMessage"), 10, failed.Name), T("TranslationChooseModel"),
                T("TranslationDismiss"), exclude: failed.Id);
            Assert.IsNull(observed);
            CollectionAssert.AreEqual(SongClipScreenwriterChoice.All.Skip(1).Select(model => model.Name).ToArray(), names);
            Assert.AreEqual(T("TranslationChooseModel"), retryText);
            Assert.AreEqual(SongClipScreenwriterChoice.All[1], choice);
        }
        finally { host.Close(); }
    });

    [TestMethod]
    public Task ScreenwriterOffersEnglishExportWhileRussianTranslationIsRunning() => OnUi(async () =>
    {
        using var fixture = new Fixture("ru");
        var attempt = fixture.Control(fixture.Project()).SelectStartAttempt();
        var analysis = new SongClipMontageAnalysis { Slots = [new(1, 0, 3)] };
        var version = new SongClipScriptVersion { Model = "executor", Complete = true };
        version.AcceptPrefix(new SongClipMontagePlan
        {
            Assistants = [new("executor", "Executor", "test-pin", "script planning")],
            Shots = [new(1, 0, 3, "The camera follows a cat across the workshop.", [], "fresh", false, [], "wide", "eye_level")]
        });
        var script = new SongClipScreenwriter(attempt, fixture.Store);
        typeof(SongClipScreenwriter).GetProperty(nameof(SongClipScreenwriter.State), BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(script, new SongClipScreenwriterState { Analysis = analysis, SourceBinding = "test-binding", Versions = [version] });
        var components = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => components.Task, _ => Task.CompletedTask, () => true);
        var host = Host(editor, dark: true, 860, 760);
        host.Show();
        var execute = typeof(SongClipScreenwriterControl).GetMethod("ExecuteAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var translation = (Task)execute.Invoke(editor,
            [new SongClipScriptJob(attempt, version.Id, "executor", Purpose: SongClipScriptPurpose.TranslateView), null, CancellationToken.None])!;
        try
        {
            Assert.IsTrue(Find<Button>(editor, "Screenwriter.MarkdownExport").IsEnabled);
            Assert.IsFalse(Find<Button>(editor, "Screenwriter.MarkdownImport").IsEnabled);
            string T(string key) => fixture.Localize.T("SongClip.Screenwriter." + key);
            string? message = null;
            string[] labels = [];
            Exception? dialogIssue = null;
            _ = host.Dispatcher.InvokeAsync(() =>
            {
                var picker = host.OwnedWindows.OfType<Window>().Single(window => window.IsVisible);
                try
                {
                    var russian = ScenarioNavigationTests.LogicalDescendants(picker).OfType<Button>()
                        .Single(button => Equals(button.Content, T("MarkdownRussian")));
                    _ = host.Dispatcher.InvokeAsync(() =>
                    {
                        var missing = host.OwnedWindows.OfType<Window>().Single(window => window.IsVisible);
                        try
                        {
                            var parts = ScenarioNavigationTests.LogicalDescendants(missing).ToArray();
                            message = parts.OfType<TextBlock>().First().Text;
                            labels = parts.OfType<Button>().Select(button => button.Content.ToString()!).ToArray();
                        }
                        catch (Exception error) { dialogIssue = error; }
                        finally { missing.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    russian.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception error) { dialogIssue = error; picker.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var export = typeof(SongClipScreenwriterControl).GetMethod("ExportMarkdownAsync", BindingFlags.NonPublic | BindingFlags.Instance)!;
            await (Task)export.Invoke(editor, null)!;
            Assert.IsNull(dialogIssue);
            Assert.AreEqual(string.Format(T("MarkdownTranslationMissing"), 0, 1), message);
            CollectionAssert.Contains(labels, T("MarkdownWaitForTranslation"));
            CollectionAssert.Contains(labels, T("MarkdownEnglish"));
        }
        finally
        {
            components.TrySetResult(false);
            await translation;
            host.Close();
        }
    });

    [TestMethod]
    public Task TimingDialogShowsImpactAndReviewNeverBlocksStart() => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var attempt = fixture.Control(fixture.Project()).SelectStartAttempt() with { Timings = "[00:04.25]Слова на стыке" };
        var analysis = new SongClipMontageAnalysis
        {
            DurationSeconds = 12, AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
            Slots = [new(1, 0, 4), new(2, 4, 8), new(3, 8, 12)]
        };
        var version = new SongClipScriptVersion { Model = "executor", Complete = true };
        version.AcceptPrefix(new SongClipMontagePlan
        {
            Assistants = [new("executor", "Executor", "test-pin", "script planning")],
            Shots = analysis.Slots.Select(slot => new SongClipMontageShot(slot.Index, slot.StartSeconds, slot.DurationSeconds,
                "A cat watches the moon from the window.", [], "fresh", false, [], "wide", "eye_level")).ToArray()
        });
        var script = new SongClipScreenwriter(attempt, fixture.Store);
        typeof(SongClipScreenwriter).GetProperty(nameof(SongClipScreenwriter.State), BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(script, new SongClipScreenwriterState { Analysis = analysis, SourceBinding = "test-binding", Versions = [version] });
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask, () => true);
        var host = Host(editor, dark: true, 860, 760);
        host.Show();
        try
        {
            Flush(host);
            var duration = Find<TextBlock>(editor, "Screenwriter.TimingDuration.1");
            Assert.AreEqual("4 с", duration.Text);
            Assert.AreEqual("", Find<TextBlock>(editor, "Screenwriter.TimingLyrics.1").Text);
            Assert.AreEqual("Слова на стыке", Find<TextBlock>(editor, "Screenwriter.TimingLyrics.2").Text);
            var expansion = EditTiming("Screenwriter.TimingEnd.1");
            Assert.Contains("Сцен в каскаде — 2", expansion);
            Assert.Contains("Строки песни изменятся в сценах 1, 2", expansion);
            Assert.AreEqual("Слова на стыке", Find<TextBlock>(editor, "Screenwriter.TimingLyrics.1").Text);
            Assert.AreEqual(Brushes.LightCoral.Color, ((SolidColorBrush)Find<Button>(editor, "Screenwriter.TimingStart.2").Foreground).Color);
            Assert.IsTrue(Find<Button>(editor, "Screenwriter.Start").IsEnabled);
            Assert.IsTrue(Find<Button>(editor, "Screenwriter.MarkdownExport").IsEnabled);
            Find<Button>(editor, "Screenwriter.TimingReviewed.2").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual(Visibility.Collapsed, Find<Button>(editor, "Screenwriter.TimingReviewed.2").Visibility);
            Assert.AreEqual(Visibility.Visible, Find<Button>(editor, "Screenwriter.TimingReviewed.3").Visibility);
            Assert.AreEqual(4.5, version.Slots(analysis)[0].EndSeconds);
            Assert.AreEqual("4,5 с", duration.Text);
            Assert.AreEqual("3,5 с", Find<TextBlock>(editor, "Screenwriter.TimingDuration.3").Text);
            Find<Button>(editor, "Screenwriter.TimingUndo").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreSame(analysis.Slots, version.Slots(analysis));
            Assert.AreEqual("4 с", duration.Text);
            Assert.AreEqual("4 с", Find<TextBlock>(editor, "Screenwriter.TimingDuration.3").Text);
            Assert.AreEqual(Visibility.Collapsed, Find<Button>(editor, "Screenwriter.TimingReviewed.3").Visibility);

            var trim = EditTiming("Screenwriter.TimingStart.2");
            Assert.Contains("Сцен в каскаде — 0", trim);
            Assert.Contains("Границы изменятся в сценах 1, 2", trim);
            Assert.AreEqual("Слова на стыке", Find<TextBlock>(editor, "Screenwriter.TimingLyrics.1").Text);
            CollectionAssert.AreEqual(new SongClipMontageSlot[] { new(1, 0, 4.5), new(2, 4.5, 8), new(3, 8, 12) },
                version.Slots(analysis));
            Assert.AreEqual("3,5 с", Find<TextBlock>(editor, "Screenwriter.TimingDuration.2").Text);
            Assert.AreEqual(Visibility.Collapsed, Find<Button>(editor, "Screenwriter.TimingReviewed.2").Visibility);

            string EditTiming(string buttonId)
            {
                var button = Find<Button>(editor, buttonId);
                string? impact = null;
                Exception? dialogIssue = null;
                _ = host.Dispatcher.InvokeAsync(() =>
                {
                    var dialog = host.OwnedWindows.OfType<Window>().Single(window => window.IsVisible);
                    try
                    {
                        Find<TextBox>(dialog, "Screenwriter.TimingInput").Text = "0:00:04.500";
                        impact = Find<TextBlock>(dialog, "Screenwriter.TimingPreview").Text;
                        var apply = Find<Button>(dialog, "Screenwriter.TimingApply");
                        Assert.IsTrue(apply.IsEnabled);
                        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception error) { dialogIssue = error; dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.IsNull(dialogIssue);
                return impact!;
            }
        }
        finally { host.Close(); }
    });

    [TestMethod]
    public Task ScreenwriterToggleBelongsOnlyToDenoAndRestoresTheProjectChoice() => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        project.ScreenwriterModel = "executor";
        fixture.Store.Save(project);
        var control = fixture.Control(project);
        var toggle = Find<CheckBox>(control, "Screenwriter.Toggle");
        Assert.AreEqual(Visibility.Collapsed, toggle.Visibility);
        Assert.IsTrue(control.SelectVariant(SongClipDeno.Mode));
        Assert.AreEqual(Visibility.Visible, toggle.Visibility);
        Assert.AreEqual(true, toggle.IsChecked);
        Assert.AreEqual("Режим сценариста", toggle.Content);
        Assert.IsTrue(control.Checkpoint());
        var reopened = fixture.Control(fixture.Store.Load(project.Id));
        Assert.AreEqual(true, Find<CheckBox>(reopened, "Screenwriter.Toggle").IsChecked);
        Assert.IsTrue(reopened.SelectVariant(PiH3Components.VariantId));
        Assert.AreEqual(Visibility.Collapsed, Find<CheckBox>(reopened, "Screenwriter.Toggle").Visibility);
    });

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public Task ScreenwriterShowsSceneTurboOnlyForTheMixedProfile(bool turbo, bool situational) => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        project.Settings.Motion.Mode = SongClipDeno.Mode;
        project.Settings.Deno = new() { Turbo = turbo, SituationalTurbo = situational };
        project.ScreenwriterModel = "executor";
        fixture.Store.Save(project);
        var attempt = fixture.Control(project).SelectStartAttempt();
        var analysis = new SongClipMontageAnalysis
        {
            DurationSeconds = 6, AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
            Slots = [new(1, 0, 3), new(2, 3, 6)]
        };
        var source = SongClipVisualProtocol.Source(attempt);
        var plan = new SongClipMontagePlan
        {
            GlobalStyle = "Anime cinematography with warm light in an enclosed workshop.",
            InputHash = SongClipMontageProtocol.InputHash(attempt, analysis),
            Assistants = [new("executor", "Executor", "test-pin", "script planning")],
            Shots = analysis.Slots.Select(slot => new SongClipMontageShot(slot.Index, slot.StartSeconds, slot.DurationSeconds,
                slot.Index == 1 ? "The camera moves slowly past a still cat in the workshop." : "The cat jumps quickly onto the workshop table.",
                SongClipVisualProtocol.TimingSlice(source.Timings, slot.StartSeconds, slot.EndSeconds).Select(cue => cue.Text).ToArray(),
                "fresh", false, [], "wide", "eye_level")).ToArray()
        };
        var version = new SongClipScriptVersion { Model = "executor", Complete = true };
        version.AcceptPrefix(plan);
        var script = new SongClipScreenwriter(attempt, fixture.Store);
        typeof(SongClipScreenwriter).GetProperty(nameof(SongClipScreenwriter.State), BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(script, new SongClipScreenwriterState { Analysis = analysis, SourceBinding = "test-binding", Versions = [version] });
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask);
        var selected = ScenarioNavigationTests.LogicalDescendants(editor).OfType<CheckBox>().Where(box =>
            AutomationProperties.GetAutomationId(box).StartsWith("SongClip.Screenwriter.SceneTurbo.", StringComparison.Ordinal)).ToArray();
        Assert.HasCount(situational ? 2 : 0, selected);
        if (!situational) return;

        var first = Find<CheckBox>(editor, "Screenwriter.SceneTurbo.1");
        var second = Find<CheckBox>(editor, "Screenwriter.SceneTurbo.2");
        Assert.AreEqual("Турбо", first.Content);
        Assert.AreEqual(true, first.IsChecked);
        Assert.AreEqual(false, second.IsChecked);
        var description = Find<TextBox>(editor, "Screenwriter.Scene.1");
        var calm = description.Text;
        description.Text = "The scene starts slowly, then the cat suddenly runs across the table.";
        Assert.AreEqual(false, first.IsChecked);
        description.Text = calm;
        first.IsChecked = false;
        second.IsChecked = true;
        var saved = JsonSerializer.Deserialize<SongClipScreenwriterState>(
            File.ReadAllText(fixture.Store.Resolve(project.Id, "screenwriter/script.json")))!;
        CollectionAssert.AreEqual(new bool?[] { false, true }, saved.Selected!.Scenes.Select(scene => scene.TurboOverride).ToArray());
        CollectionAssert.AreEqual(new[] { new SongClipSceneAcceleration(false, "manual"), new SongClipSceneAcceleration(true, "manual") },
            script.Approve(version).ApprovedScript!.Plan.Shots.Select(shot => shot.SceneAcceleration).ToArray());
    });

    [TestMethod]
    public Task ExportOffersTheVerifiedKandinskyInputAfterReopening() => OnUi(async () =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        var control = fixture.Control(project);
        Assert.IsTrue(control.SelectVariant(SongClipDeno.Mode));
        project = fixture.Store.Load(project.Id);
        project.Settings.Deno = new(3840, 2160) { Quality = DenoQuality.Kandinsky };
        fixture.Store.Save(project);
        var attempt = fixture.Control(project).SelectStartAttempt();
        project.PendingAttemptId = attempt.Id;
        fixture.Store.Save(project);
        fixture.Store.EnsureAttemptSnapshot(attempt);
        var work = fixture.Store.Resolve(project.Id, "attempts/" + attempt.Id);
        var raw = Path.Combine(work, "montage-raw.mp4");
        Assert.IsFalse(Find<Button>(fixture.Control(project), "Export").IsEnabled);
        var bytes = new byte[] { 10, 20, 30, 40 };
        await File.WriteAllBytesAsync(raw, bytes);
        var outputSha256 = await H3MontageBinding.HashAsync(raw, CancellationToken.None);
        SongClipStore.Atomic(Path.Combine(work, "worker-result.json"),
            new { generationMode = SongClipModes.Montage, output = raw, outputBytes = bytes.Length, outputSha256 });
        var reopened = fixture.Control(project);
        var export = Find<Button>(reopened, "Export");
        var window = Host(reopened, dark: true, 1340, 820);
        window.Show();
        try
        {
            Flush(window);
            Assert.IsTrue(export.IsEnabled);
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreEqual("Экспорт без улучшения Kandinsky…",
                export.ContextMenu!.Items.OfType<MenuItem>().Single().Header);
            export.ContextMenu.IsOpen = false;
        }
        finally { window.Close(); }

        var source = SongClipKandinskyExport.Find(fixture.Store, project)!;
        var destination = fixture.File("export.mp4");
        await SongClipKandinskyExport.SaveAsync(source, destination, CancellationToken.None);
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(destination));
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(raw));
        Assert.AreEqual(attempt.Id, fixture.Store.Load(project.Id).PendingAttemptId);
        await File.WriteAllBytesAsync(raw, [40, 30, 20, 10]);
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => SongClipKandinskyExport.SaveAsync(source, destination, CancellationToken.None));
        CollectionAssert.AreEqual(bytes, await File.ReadAllBytesAsync(destination));
        await File.WriteAllBytesAsync(Path.Combine(work, "clip.mp4"), bytes);
        Assert.IsNull(SongClipKandinskyExport.Find(fixture.Store, project));
    });

    [TestMethod]
    public Task LegacyDefaultKeepsOptionalModeSettingsAbsentAndItsSnapshotUnchanged() => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        var control = fixture.Control(project);
        var mode = Find<ComboBox>(control, "ClipMode");
        Assert.AreEqual(0, mode.SelectedIndex);
        Assert.AreEqual(Visibility.Collapsed, Parent(Find<ComboBox>(control, "MontageClipSeconds")).Visibility);
        Assert.IsTrue(control.Checkpoint());
        var saved = fixture.Store.Load(project.Id);
        Assert.IsNull(saved.Settings.Motion.Mode); Assert.IsNull(saved.Settings.Montage);
        var json = JsonSerializer.Serialize(saved.Settings);
        Assert.DoesNotContain("\"Mode\"", json); Assert.DoesNotContain("\"Montage\"", json);

        var legacy = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, project.Song,
            project.Reference, project.Name, project.Lyrics, project.Timings, saved.Settings with { Seed = 123 }, "", 8)
        { Model = project.Model };
        saved.PendingAttemptId = legacy.Id; fixture.Store.Save(saved); fixture.Store.EnsureAttemptSnapshot(legacy);
        var snapshot = fixture.Store.Resolve(project.Id, "attempts/" + legacy.Id + "/snapshot.json");
        var before = File.ReadAllBytes(snapshot);
        var reopened = fixture.Control(saved);
        Assert.AreEqual("", fixture.Store.Load(project.Id).PendingAttemptId);
        Assert.IsFalse(reopened.TryValidateStartAttempt(legacy));
        Assert.IsTrue(reopened.SelectVariant(SongClipDeno.Mode));
        Assert.AreNotEqual(legacy.Id, reopened.SelectStartAttempt().Id,
            "A different rendering contract must not silently resume the connected attempt.");
        CollectionAssert.AreEqual(before, File.ReadAllBytes(snapshot));
    });

    [TestMethod]
    [DataRow("1280 × 720", 1280, 720, "512 × 288|1024 × 576", 1024, 576)]
    [DataRow("720 × 1280", 720, 1280, "288 × 512|576 × 1024", 576, 1024)]
    [DataRow("720 × 720", 720, 720, "512 × 512", 768, 768)]
    public Task NewMontageAndGlitchframeMatchOutputOrientation(
        string outputLabel, int width, int height, string supported, int glitchWidth, int glitchHeight) => OnUi(() =>
    {
        using var fixture = new Fixture("en");
        var control = fixture.Control(fixture.Project());
        Find<ComboBox>(control, "ClipMode").SelectedIndex = 1;
        var output = Find<ComboBox>(control, "Size");
        output.SelectedItem = output.Items.Cast<object>().Single(item => item.ToString() == outputLabel);

        var generation = Find<ComboBox>(control, "MotionSize");
        CollectionAssert.AreEqual(supported.Split('|'), generation.Items.Cast<object>().Select(item => item.ToString()).ToArray());
        var settings = control.SelectStartAttempt().Settings;
        Assert.AreEqual((width, height), (settings.Width, settings.Height));
        var montage = settings.Montage!;
        Assert.AreEqual((long)width * montage.Height, (long)height * montage.Width);
        Assert.AreEqual((glitchWidth, glitchHeight), GlitchframeRunner.BackgroundSize(width, height, fixture.File("unstarted.json")));

        var host = Host(control, dark: true, 1340, 820);
        host.Show();
        try
        {
            Flush(host);
            foreach (var (picker, pixels) in new[] { (output, Math.Min(width, height)) })
            {
                var templateRoot = (Grid)VisualTreeHelper.GetChild(picker, 0);
                var presenter = templateRoot.Children.OfType<ContentPresenter>().Single();
                var row = (StackPanel)VisualTreeHelper.GetChild(presenter, 0);
                var label = row.Children.OfType<TextBlock>().Single();
                var icon = row.Children.OfType<Grid>().Single().Children.OfType<Border>().Single();
                Assert.AreEqual($"{pixels}p", label.Text);
                Assert.IsTrue(icon.Width > 0 && icon.Height > 0);
                Assert.AreEqual(width.CompareTo(height), icon.Width.CompareTo(icon.Height));
            }
        }
        finally { host.Close(); }
    });

    [TestMethod]
    [DataRow("1920 × 1080", 1920, 1080)]
    [DataRow("3840 × 2160", 3840, 2160)]
    [DataRow("1080 × 1920", 1080, 1920)]
    [DataRow("2160 × 3840", 2160, 3840)]
    public Task DenoPickerKeepsItsOwnFourOutputSizes(string choice, int width, int height) => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        var control = fixture.Control(project);
        var output = Find<ComboBox>(control, "Size");
        output.SelectedItem = output.Items.Cast<object>().Single(size => size.ToString() == "720 × 1280");

        Assert.IsTrue(control.SelectVariant(SongClipDeno.Mode));
        CollectionAssert.AreEqual(new[] { "1920 × 1080", "3840 × 2160", "1080 × 1920", "2160 × 3840" },
            output.Items.Cast<object>().Select(size => size.ToString()).ToArray());
        Assert.AreEqual(Visibility.Collapsed, ((FrameworkElement)Parent(Find<ComboBox>(control, "MotionSize")).Parent).Visibility);
        output.SelectedItem = output.Items.Cast<object>().Single(item => item.ToString() == choice);

        var saved = fixture.Store.Load(project.Id);
        Assert.AreEqual(new SongClipDenoSettings(width, height), saved.Settings.Deno);
        Assert.AreEqual((720, 1280), (saved.Settings.Width, saved.Settings.Height));
        var reopened = fixture.Control(saved);
        Assert.AreEqual(choice, Find<ComboBox>(reopened, "Size").SelectedItem?.ToString());
        var attempt = reopened.SelectStartAttempt();
        Assert.AreEqual(SongClipDeno.Mode, attempt.Settings.Motion.Mode);
        H3MontageRunner.ValidateSettings(attempt);
        var generation = SongClipDeno.Generation(attempt.Settings);
        Assert.AreEqual(width.CompareTo(height), generation.Width.CompareTo(generation.Height));
        Assert.ThrowsExactly<InvalidDataException>(() => H3MontageRunner.ValidateSettings(
            attempt with { Settings = attempt.Settings with { Deno = new(1280, 720) } }));
        Assert.IsTrue(reopened.SelectVariant(PiH3Components.VariantId));
        Assert.AreEqual("720 × 1280", Find<ComboBox>(reopened, "Size").SelectedItem?.ToString());
        Assert.IsTrue(reopened.SelectVariant(SongClipDeno.Mode));
        Assert.AreEqual(choice, Find<ComboBox>(reopened, "Size").SelectedItem?.ToString());
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task DenoAccelerationIsOptionalAndSavedWithTheProject(string language) => OnUi(() =>
    {
        using var fixture = new Fixture(language);
        var project = fixture.Project();
        var control = fixture.Control(project);
        var option = Find<CheckBox>(control, "DenoAccelerate");
        Assert.AreEqual(Visibility.Collapsed, option.Visibility);
        Assert.IsTrue(control.SelectVariant(SongClipDeno.Mode));
        Assert.AreEqual(Visibility.Visible, option.Visibility);
        Assert.AreEqual(false, option.IsChecked);
        Assert.AreEqual(language == "ru" ? "Ускорить генерацию" : "Speed up generation", option.Content);
        StringAssert.Contains((string)option.ToolTip, "1–2");
        Assert.IsFalse(JsonSerializer.Serialize(fixture.Store.Load(project.Id).Settings.Deno).Contains("Accelerate", StringComparison.Ordinal));

        option.IsChecked = true;
        var reopened = fixture.Control(fixture.Store.Load(project.Id));
        Assert.AreEqual(true, Find<CheckBox>(reopened, "DenoAccelerate").IsChecked);
        var attempt = reopened.SelectStartAttempt();
        Assert.IsTrue(SongClipDeno.Accelerated(attempt));
        H3MontageRunner.ValidateSettings(attempt);
        Assert.IsTrue(reopened.SelectVariant(PiH3Components.VariantId));
        Assert.AreEqual(Visibility.Collapsed, Find<CheckBox>(reopened, "DenoAccelerate").Visibility);
        Assert.IsFalse(SongClipDeno.Accelerated(reopened.SelectStartAttempt()));
        Assert.IsTrue(reopened.SelectVariant(SongClipDeno.Mode));
        Assert.AreEqual(true, Find<CheckBox>(reopened, "DenoAccelerate").IsChecked);

        var root = Path.GetFullPath(fixture.File("models"));
        var ids = SongClipDenoComponents.AcceleratedCards(root).Select(card => card.ModelArtifactId).ToArray();
        Assert.IsFalse(SongClipVariantCatalog.Cards(SongClipDeno.Mode, root).Any(card => ids.Contains(card.ModelArtifactId)));
        Assert.IsTrue(ids.All(id => SongClipVariantCatalog.Cards(SongClipDeno.Mode, root, true).Any(card => card.ModelArtifactId == id)));
        Assert.IsFalse(H3MontageBinding.AdapterFiles(deno: true).Any(file => file.Path == SongClipDeno.AcceleratedWorker));
        Assert.IsTrue(H3MontageBinding.AdapterFiles(deno: true, accelerated: true).Any(file => file.Path == SongClipDeno.AcceleratedWorker));
    });

    [TestMethod]
    [DataRow("ru", false, false)]
    [DataRow("en", true, true)]
    public Task DenoTurboForcesAccelerationAndRestoresTheSavedManualChoice(string language, bool manual, bool situational) => OnUi(() =>
    {
        using var fixture = new Fixture(language);
        var project = fixture.Project();
        var control = fixture.Control(project);
        var turbo = Find<CheckBox>(control, "DenoTurbo");
        var acceleration = Find<CheckBox>(control, "DenoAccelerate");
        Assert.AreEqual(Visibility.Collapsed, turbo.Visibility);
        Assert.IsTrue(control.SelectVariant(SongClipDeno.Mode));
        Assert.AreEqual(Visibility.Visible, turbo.Visibility);
        Assert.AreEqual(language == "ru" ? "Турбо-ускорение" : "Turbo acceleration", turbo.Content);
        StringAssert.Contains((string)turbo.ToolTip, language == "ru" ? "Быстрые движения могут выглядеть хуже" : "Fast motion may look worse");
        Assert.AreEqual(false, turbo.IsChecked);
        Assert.IsFalse(JsonSerializer.Serialize(fixture.Store.Load(project.Id).Settings.Deno).Contains("Turbo", StringComparison.Ordinal));
        acceleration.IsChecked = manual;

        var host = Host(control, dark: true, 1160, 720);
        host.Show();
        void OpenPicker(Action<Window> choose)
        {
            var interaction = Dispatcher.CurrentDispatcher.InvokeAsync(() =>
            {
                var picker = host.OwnedWindows.Cast<Window>().Single(window =>
                    AutomationProperties.GetAutomationId(window) == "SongClip.DenoTurboMode");
                try { choose(picker); }
                catch { picker.Close(); throw; }
            }, DispatcherPriority.ApplicationIdle);
            turbo.IsChecked = true;
            interaction.Task.GetAwaiter().GetResult();
        }
        try
        {
            OpenPicker(window => window.Close());
            Assert.AreEqual(false, turbo.IsChecked);
            Assert.AreEqual(manual, acceleration.IsChecked);
            OpenPicker(window =>
            {
                var full = Find<Button>(window, "DenoTurboFull");
                var mixed = Find<Button>(window, "DenoTurboSituational");
                Assert.AreEqual(language == "ru" ? "Полное ускорение" : "Full acceleration", full.Content);
                Assert.AreEqual(language == "ru" ? "Ситуативный режим" : "Situational mode", mixed.Content);
                (situational ? mixed : full).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
        }
        finally { host.Close(); }
        Assert.AreEqual(true, acceleration.IsChecked);
        Assert.IsFalse(acceleration.IsEnabled);
        Assert.IsTrue(ToolTipService.GetShowOnDisabled(acceleration));
        Assert.AreEqual(fixture.Localize.T("SongClip.DenoAccelerateWithTurbo"), acceleration.ToolTip);
        var size = Find<ComboBox>(control, "Size");
        size.SelectedItem = size.Items.Cast<object>().Single(item => item.ToString() == "2160 × 3840");
        var saved = fixture.Store.Load(project.Id);
        Assert.AreEqual(new SongClipDenoSettings(2160, 3840) { Accelerate = manual, Turbo = true, SituationalTurbo = situational }, saved.Settings.Deno);
        var reopened = fixture.Control(saved);
        var reopenedTurbo = Find<CheckBox>(reopened, "DenoTurbo");
        var reopenedAcceleration = Find<CheckBox>(reopened, "DenoAccelerate");
        Assert.AreEqual(true, reopenedTurbo.IsChecked);
        Assert.AreEqual(true, reopenedAcceleration.IsChecked);
        Assert.IsFalse(reopenedAcceleration.IsEnabled);
        var attempt = reopened.SelectStartAttempt();
        H3MontageRunner.ValidateSettings(attempt);
        Assert.IsTrue(SongClipDeno.IsTurbo(attempt));
        Assert.AreEqual(1, attempt.DenoRevision);
        Assert.AreEqual(11, SongClipDeno.Generation(attempt.Settings, attempt.DenoRevision).Steps);
        Assert.IsTrue(SongClipDeno.Accelerated(attempt));
        Assert.AreEqual(situational, SongClipDeno.IsSituational(attempt));

        reopenedTurbo.IsChecked = false;
        Assert.AreEqual(manual, reopenedAcceleration.IsChecked);
        Assert.IsTrue(reopenedAcceleration.IsEnabled);
        Assert.AreEqual(new SongClipDenoSettings(2160, 3840) { Accelerate = manual }, fixture.Store.Load(project.Id).Settings.Deno);
        Assert.IsTrue(SongClipDeno.IsTurbo(attempt), "Changing the draft must preserve the prepared attempt.");
        Assert.AreEqual(manual, SongClipDeno.Accelerated(reopened.SelectStartAttempt()));
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task MontageJournalShowsDiskSpaceBeforeAndAfterFirstShot(string language) => OnUi(() =>
    {
        using var fixture = new Fixture(language);
        var control = fixture.Control(fixture.Project());
        var queue = typeof(SongClipControl).GetMethod("QueueGenerationProgress", BindingFlags.NonPublic | BindingFlags.Instance)!;
        queue.Invoke(control, [0d, """{"kind":"space-estimate","availableBytes":8589934592,"projectedRemainingShotBytes":null}"""]);
        queue.Invoke(control, [.1d, """{"kind":"space-estimate","availableBytes":7516192768,"projectedRemainingShotBytes":2147483648}"""]);
        typeof(SongClipControl).GetMethod("FlushGenerationProgress", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(control, [false]);

        var journal = Find<TextBox>(control, "Log").Text;
        Assert.Contains(string.Format(fixture.Localize.T("SongClip.MontageSpaceBeforeFirstShot"), "8 GB"), journal);
        Assert.Contains(string.Format(fixture.Localize.T("SongClip.MontageSpaceEstimate"), "2 GB", "7 GB"), journal);
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task SwitchingModesKeepsIndependentSettingsWithinTheSameProject(string language) => OnUi(() =>
    {
        using var fixture = new Fixture(language);
        var project = fixture.Project(); var control = fixture.Control(project);
        var mode = Find<ComboBox>(control, "ClipMode");
        var size = Find<ComboBox>(control, "MotionSize"); var steps = Find<ComboBox>(control, "MotionSteps");
        var duration = Find<ComboBox>(control, "MontageClipSeconds");
        var output = Find<ComboBox>(control, "Size");
        output.SelectedItem = output.Items.Cast<object>().Single(item => item.ToString() == "720 × 1280");
        size.SelectedIndex = 1; steps.SelectedItem = 30;
        var connected = fixture.Store.Load(project.Id).Settings.Motion;
        Assert.AreEqual("576 × 1024", size.SelectedItem?.ToString());
        mode.SelectedIndex = 1;
        Assert.AreEqual(0, size.SelectedIndex); Assert.AreEqual(20, steps.SelectedItem); Assert.AreEqual(5, duration.SelectedItem);
        Assert.AreEqual(Visibility.Visible, Parent(duration).Visibility);
        size.SelectedIndex = 0; steps.SelectedItem = 12; duration.SelectedItem = 8;
        var montage = fixture.Store.Load(project.Id);
        Assert.AreEqual(project.Id, montage.Id); Assert.AreEqual(project.Song, montage.Song);
        Assert.AreEqual(project.Lyrics, montage.Lyrics); Assert.AreEqual(project.Timings, montage.Timings);
        Assert.AreEqual(connected with { Mode = "montage" }, montage.Settings.Motion);
        Assert.AreEqual(new SongClipMontageSettings { Width = 288, Height = 512, Steps = 12, ClipSeconds = 8 }, montage.Settings.Montage);
        mode.SelectedIndex = 0;
        Assert.AreEqual(1, size.SelectedIndex); Assert.AreEqual(30, steps.SelectedItem);
        Assert.AreEqual(Visibility.Collapsed, Parent(duration).Visibility);
        Assert.IsTrue(control.Checkpoint());
        var returned = fixture.Store.Load(project.Id);
        Assert.AreEqual(connected, returned.Settings.Motion);
        Assert.AreEqual(montage.Settings.Montage, returned.Settings.Montage);
        var reopened = fixture.Control(returned);
        Find<ComboBox>(reopened, "ClipMode").SelectedIndex = 1;
        Assert.AreEqual("288 × 512", Find<ComboBox>(reopened, "MotionSize").SelectedItem?.ToString());
        Assert.AreEqual(12, Find<ComboBox>(reopened, "MotionSteps").SelectedItem);
        Assert.AreEqual(8, Find<ComboBox>(reopened, "MontageClipSeconds").SelectedItem);
        Assert.IsInstanceOfType<Button>(Find<Button>(control,"Model"));
        Assert.AreEqual("h3_music_context",SongClipVariantCatalog.Find("montage").Model);

    });

    [TestMethod]
    public Task BusyModeCannotChangeAndHistoryUsesTheSavedResultMode() => OnUi(() =>
    {
        using var fixture = new Fixture("en"); var project = fixture.Project(); var control = fixture.Control(project);
        var mode = Find<ComboBox>(control, "ClipMode");
        typeof(SongClipControl).GetField("_busy", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(control, true);
        typeof(SongClipControl).GetMethod("SetInputs", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(control, [false]);
        Assert.IsFalse(mode.IsEnabled); Assert.IsFalse(Find<ComboBox>(control, "MontageClipSeconds").IsEnabled);
        mode.SelectedIndex = 1;
        Assert.IsNull(fixture.Store.Load(project.Id).Settings.Motion.Mode);
        var result = new SongClipResult("result", "results/clip.mp4", "h3_music_context", 20, DateTimeOffset.UtcNow);
        var label = typeof(SongClipControl).GetMethod("ResultLabel", BindingFlags.NonPublic | BindingFlags.Instance)!;
        var connected = (string)label.Invoke(control, [result])!;
        var montage = (string)label.Invoke(control, [result with { Mode = "montage" }])!;
        Assert.Contains(fixture.Localize.T("SongClip.ConnectedMode"), connected);
        Assert.Contains(fixture.Localize.T("SongClip.MontageMode"), montage);
        Assert.DoesNotContain(fixture.Localize.T("SongClip.MontageMode"), connected);
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task PausedAttemptKeepsItsVisibleModeAndParametersLockedUntilItIsStopped(string language) => OnUi(async () =>
    {
        using var fixture = new Fixture(language); var project = fixture.Project();
        project.Settings = SongClipProject.DefaultDenoSettings() with { Prompt = "" };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, project.Song, "", project.Name,
            project.Lyrics, project.Timings, project.Settings with { Seed = 123 }, "", 8) { Model = project.Model };
        project.PendingAttemptId = attempt.Id; fixture.Store.Save(project); fixture.Store.EnsureAttemptSnapshot(attempt);
        var snapshot = fixture.Store.Resolve(project.Id, "attempts/" + attempt.Id + "/snapshot.json");
        var before = File.ReadAllBytes(snapshot);
        var controller = new BackgroundOperationController(new BackgroundOperationStore(fixture.File("background.json")));
        ApplicationBackgroundOperations.Current = controller;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var lifetime = new CancellationTokenSource();
        var state = new BackgroundOperationState { Kind = H3MusicRunner.Kind, Title = "H3", Project = project.Id,
            Input = JsonSerializer.SerializeToElement(attempt) };
        var work = controller.RunAsync(state, async token =>
        {
            entered.TrySetResult(); await Task.Delay(Timeout.Infinite, token); return 1;
        }, () => Task.CompletedTask, lifetime.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var control = fixture.Control(project); control.Configure(fixture.Localize.T, Path.GetTempPath(), 8);
            var refresh = typeof(SongClipControl).GetMethod("RefreshGenerationActions", BindingFlags.Instance | BindingFlags.NonPublic)!;
            refresh.Invoke(control, null);
            Assert.IsFalse(Find<ComboBox>(control, "ClipMode").IsEnabled);
            await controller.PauseAsync();
            Assert.AreEqual(BackgroundOperationPhase.Paused, controller.State!.Phase);
            refresh.Invoke(control, null);
            typeof(SongClipControl).GetMethod("UpdateStatus", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(control, null);
            var status = (TextBlock)typeof(SongClipControl).GetField("_status", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(control)!;
            Assert.AreEqual(fixture.Localize.T("SongClip.Paused"), status.Text);
            foreach (var id in new[] { "ClipMode", "MotionSize", "MotionSteps", "MontageClipSeconds" })
                Assert.IsFalse(Find<ComboBox>(control, id).IsEnabled, "A parked immutable attempt still owns " + id);
            Assert.IsFalse(Find<Button>(control,"Model").IsEnabled);
            Assert.IsTrue(Find<Button>(control, "Generate").IsEnabled);
            Assert.AreEqual(fixture.Localize.T("SongClip.Resume"), AutomationProperties.GetName(Find<Button>(control, "Generate")));
            var mode = Find<ComboBox>(control, "ClipMode");
            var peer = new ComboBoxAutomationPeer(mode);
            Assert.ThrowsExactly<ElementNotEnabledException>(() => ((IExpandCollapseProvider)peer).Expand());
            Assert.AreEqual(1, mode.SelectedIndex);
            Assert.IsTrue(control.Checkpoint());
            Assert.AreEqual(SongClipDeno.Mode, fixture.Store.Load(project.Id).Settings.Motion.Mode);
            CollectionAssert.AreEqual(before, File.ReadAllBytes(snapshot));
        }
        finally
        {
            lifetime.Cancel();
            try { await work.WaitAsync(TimeSpan.FromSeconds(5)); } catch (OperationCanceledException) { }
        }
    });

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task MontageProgressUsesReadableRhythmAndAssemblyStages(string language) => OnUi(() =>
    {
        using var fixture = new Fixture(language); var control = fixture.Control(fixture.Project());
        var format = typeof(SongClipControl).GetMethod("FormatEngineProgress", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var (stage, key) in new[] { ("montage-analysis", "MontageAnalysis"), ("montage-assembly", "MontageAssembly") })
            Assert.AreEqual(fixture.Localize.T("SongClip." + key), format.Invoke(control, [JsonSerializer.Serialize(new { kind = "stage", stage })]));
        var ready = JsonSerializer.Serialize(new { kind = "analysis", slots = new[] { new { index = 1 }, new { index = 2 } } });
        Assert.AreEqual(string.Format(System.Globalization.CultureInfo.CurrentCulture, fixture.Localize.T("SongClip.MontageAnalysisReady"), 2), format.Invoke(control, [ready]));
    });

    [TestMethod]
    [DataRow("ru", true, 1700, 960)]
    [DataRow("ru", false, 860, 560)]
    [DataRow("en", false, 1700, 960)]
    [DataRow("en", true, 860, 560)]
    public Task HistoricalModesStayHiddenInThemedWorkspace(string language, bool dark, int width, int height) => OnUi(() =>
    {
        using var fixture = new Fixture(language); var control = fixture.Control(fixture.Project());
        var host = Host(control, dark, width, height);
        try
        {
            host.Show(); Flush(host);
            var mode = Find<ComboBox>(control, "ClipMode");
            Assert.AreEqual(fixture.Localize.T("SongClip.ClipMode"), AutomationProperties.GetName(mode));
            Assert.IsFalse(mode.IsVisible);
            Assert.IsFalse(Find<ComboBox>(control, "MontageClipSeconds").IsVisible);
            Assert.IsTrue(Find<Button>(control, "Model").IsVisible);
            Assert.IsFalse(Find<Button>(control, "Generate").IsEnabled);
            WriteEvidence(host, language, dark, width, height, 0);
        }
        finally { host.Close(); Flush(host); }
    });

    private static FrameworkElement Parent(FrameworkElement element) => (FrameworkElement)LogicalTreeHelper.GetParent(element);
    private static T Find<T>(DependencyObject root, string id) where T : DependencyObject =>
        ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
            .Single(element => AutomationProperties.GetAutomationId(element) == "SongClip." + id);

    private sealed class Fixture : IDisposable
    {
        private readonly VideoPreparationTests.TestFiles _files = new();
        private readonly BackgroundOperationController? _previous = ApplicationBackgroundOperations.Current;
        internal SongClipStore Store { get; }
        internal LocalizationService Localize { get; } = new();
        internal Fixture(string language)
        {
            Store = new(_files.File("projects")); Localize.Load(language); ApplicationBackgroundOperations.Current = null;
        }
        internal SongClipProject Project()
        {
            var project = new SongClipProject { Model = "h3_music_context", Name = "Song", Song = "attachments/song.wav",
                Lyrics = "A cat watches the moon.", Timings = "[00:01.00]A cat watches the moon.", Settings = new() { Prompt = "" } };
            Store.Save(project); return project;
        }
        internal SongClipControl Control(SongClipProject project)
        {
            var control = new SongClipControl(Localize.T, Store); control.OpenProject(project.Id); return control;
        }
        internal string File(string relative) => _files.File(relative);
        public void Dispose() { ApplicationBackgroundOperations.Current = _previous; _files.Dispose(); }
    }

    private static Window Host(FrameworkElement control, bool dark, double width, double height)
    {
        var host = new Window { Content = control, Width = width, Height = height, ShowInTaskbar = false, ShowActivated = false };
        foreach (var key in new[] { "UiBodyFontSize", "UiButtonFontSize", "UiSmallFontSize", "UiTinyFontSize" }) host.Resources[key] = 14d;
        host.Resources["PanelBrush"] = dark ? new SolidColorBrush(Color.FromRgb(23, 32, 50)) : Brushes.WhiteSmoke;
        host.Resources["WindowBackgroundBrush"] = dark ? new SolidColorBrush(Color.FromRgb(15, 23, 38)) : Brushes.White;
        host.Resources["TextPrimaryBrush"] = dark ? Brushes.White : Brushes.Black;
        host.Resources["TextSecondaryBrush"] = dark ? Brushes.LightGray : Brushes.DimGray;
        host.Resources["SecondaryButtonBackgroundBrush"] = host.Resources["PanelBrush"];
        host.Resources["InputBrush"] = host.Resources["PanelBrush"];
        host.Resources["LineBrush"] = Brushes.Gray; host.Resources["AccentBrush"] = Brushes.RoyalBlue;
        host.SetResourceReference(Window.BackgroundProperty, "WindowBackgroundBrush");
        host.SetResourceReference(Window.ForegroundProperty, "TextPrimaryBrush");
        return host;
    }

    private static void WriteEvidence(Window host, string language, bool dark, int width, int height, int mode)
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_SONG_MONTAGE_EVIDENCE");
        if (string.IsNullOrWhiteSpace(root)) return;
        Directory.CreateDirectory(root);
        var image = new RenderTargetBitmap((int)Math.Ceiling(host.ActualWidth), (int)Math.Ceiling(host.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(host); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(root, $"montage-{language}-{(dark ? "dark" : "light")}-{width}x{height}-{mode}.png")); encoder.Save(file);
    }

    private static void Flush(Window window) { window.UpdateLayout(); Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout(); }
    private static Task OnUi(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { action(); done.SetResult(); }
            catch (Exception error) { done.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return done.Task.WaitAsync(TimeSpan.FromSeconds(35));
    }

    private static Task OnUi(Func<Task> action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
            dispatcher.BeginInvoke(async () =>
            {
                try { await action(); done.SetResult(); }
                catch (Exception error) { done.SetException(error); }
                finally { dispatcher.InvokeShutdown(); }
            });
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return done.Task.WaitAsync(TimeSpan.FromSeconds(35));
    }
}
