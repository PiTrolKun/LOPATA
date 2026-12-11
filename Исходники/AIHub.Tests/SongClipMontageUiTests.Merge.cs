using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    [DataRow(false, "MergeFirst")]
    [DataRow(false, "MergeSecond")]
    [DataRow(false, "MergeBoth")]
    [DataRow(true, "MergeBoth")]
    public Task MergeDialogSavesTheChosenDescriptionAndKeepsTheOuterCuts(bool longPair, string answer) => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        project.Settings.Motion.Mode = SongClipDeno.Mode;
        fixture.Store.Save(project);
        var attempt = fixture.Control(project).SelectStartAttempt();
        var end = longPair ? 21 + 1d / 24 : 18;
        var cut = longPair ? 11 : 10;
        var analysis = new SongClipMontageAnalysis
        {
            DurationSeconds = end + 4, AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
            Slots = [new(1, 0, 3), new(2, 3, cut), new(3, cut, end), new(4, end, end + 4)]
        };
        var descriptions = new[] { "A wide shot opens on the road under a dim moon.",
            "The same traveler starts to sing beside the tree.",
            "The traveler finishes the phrase while looking at the sky.",
            "Soft clouds drift above the trees at dawn." };
        var version = new SongClipScriptVersion { Model = "executor", Complete = true };
        var plan = new SongClipMontagePlan
        {
            GlobalStyle = "The ambient light maintains a subdued, cinematic palette throughout the song.",
            Assistants = [new("executor", "Executor", "test-pin", "script planning")],
            Shots = analysis.Slots.Select(slot => new SongClipMontageShot(slot.Index, slot.StartSeconds, slot.DurationSeconds,
                descriptions[slot.Index - 1], slot.Index == 1 ? ["A cat watches the moon."] : [],
                "fresh", false, [], "wide", "eye_level")).ToArray()
        };
        version.AcceptPrefix(plan);
        version.Scenes[1].Revisions[0] = version.Scenes[1].Current with { RussianText = "Путник начинает петь у дерева." };
        version.Scenes[2].Revisions[0] = new(descriptions[2], new("second", "Second", "test-pin", "scene editing"))
            { RussianText = "Путник заканчивает фразу, глядя в небо." };
        var script = new SongClipScreenwriter(attempt, fixture.Store);
        var state = new SongClipScreenwriterState { Analysis = analysis, SourceBinding = "test-binding", Versions = [version] };
        typeof(SongClipScreenwriter).GetProperty(nameof(SongClipScreenwriter.State), BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(script, state);
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask, () => true);
        var host = Host(editor, dark: true, 860, 760);
        host.Resources["UiSmallFontSize"] = 12d;
        host.Show();
        try
        {
            Flush(host);
            Assert.AreEqual(Visibility.Collapsed, Find<Button>(editor, "Screenwriter.MergePrevious.1").Visibility);
            var merge = Find<Button>(editor, "Screenwriter.MergePrevious.2");
            Assert.AreEqual("↑ ↓", merge.Content);
            Assert.AreEqual("Объединить с предыдущей сценой", merge.ToolTip);
            var heading = (FrameworkElement)LogicalTreeHelper.GetParent(merge);
            var listen = Find<Button>(editor, "Screenwriter.TimingListen.2");
            var startButton = Find<Button>(editor, "Screenwriter.TimingStart.2");
            var endButton = Find<Button>(editor, "Screenwriter.TimingEnd.2");
            var duration = Find<TextBlock>(editor, "Screenwriter.TimingDuration.2");
            Assert.AreEqual(12d, duration.FontSize);
            Assert.AreEqual(longPair ? "8 с" : "7 с", duration.Text);
            foreach (var width in new[] { 1340, 860 })
            {
                host.Width = width;
                Flush(host);
                var middle = merge.TranslatePoint(new Point(merge.ActualWidth / 2, 0), heading).X;
                Assert.AreEqual(heading.ActualWidth / 2, middle, .75);
                Assert.IsTrue(listen.TranslatePoint(new Point(listen.ActualWidth, 0), heading).X <= middle - merge.ActualWidth / 2);
                var start = startButton.TranslatePoint(new Point(0, 0), heading);
                var finish = endButton.TranslatePoint(new Point(endButton.ActualWidth, endButton.ActualHeight), heading);
                var caption = duration.TranslatePoint(new Point(duration.ActualWidth / 2, 0), heading);
                Assert.AreEqual((start.X + finish.X) / 2, caption.X, .75);
                Assert.IsTrue(caption.Y >= finish.Y);
                if (answer == "MergeFirst") WriteEvidence(host, "ru", dark: true, width, 760, 0);
            }
            AnswerMerge(null);
            Assert.AreSame(version, state.Selected);
            Assert.HasCount(1, state.Versions);
            AnswerMerge(answer);

            var merged = state.Selected!;
            var slots = merged.Slots(analysis);
            CollectionAssert.AreEqual(longPair
                ? new SongClipMontageSlot[] { new(1, 0, 3), new(2, 3, 12), new(3, 12, end), new(4, end, end + 4) }
                : [new(1, 0, 3), new(2, 3, 18), new(3, 18, 22)], slots);
            Assert.AreEqual(descriptions[3], merged.Scenes[^1].Current.Text);
            var description = merged.Scenes[1].Current;
            if (answer == "MergeBoth")
            {
                Assert.Contains(descriptions[1], description.Text);
                Assert.Contains(descriptions[2], description.Text);
                Assert.Contains("Затем", description.RussianText!);
                Assert.AreEqual(2, description.EnglishModels.Count());
            }
            else Assert.AreEqual(descriptions[answer == "MergeFirst" ? 1 : 2], description.Text);
            var approved = script.Approve(merged).ApprovedScript!;
            CollectionAssert.AreEqual(analysis.Slots, approved.OriginalSlots!);
            Assert.AreEqual(longPair ? "continue" : "fresh", approved.Plan.Shots[2].Transition);
            if (longPair) Assert.AreEqual(description.Text, approved.Plan.Shots[2].Prompt);
            Assert.AreEqual(longPair ? "9 с" : "15 с", Find<TextBlock>(editor, "Screenwriter.TimingDuration.2").Text);
            if (longPair) Assert.AreEqual("9,04 с", Find<TextBlock>(editor, "Screenwriter.TimingDuration.3").Text);
            Assert.IsTrue(Find<Button>(editor, "Screenwriter.Start").IsEnabled);
            Assert.IsTrue(Find<Button>(editor, "Screenwriter.MarkdownExport").IsEnabled);

            var undo = RowButton("Screenwriter.Back");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.AreSame(version, state.Selected);
            Assert.AreSame(analysis.Slots, version.Slots(analysis));
            Assert.AreEqual(descriptions[2], version.Scenes[2].Current.Text);
            Assert.AreEqual(longPair ? "8 с" : "7 с", Find<TextBlock>(editor, "Screenwriter.TimingDuration.2").Text);

            void AnswerMerge(string? selection)
            {
                Exception? issue = null;
                _ = host.Dispatcher.InvokeAsync(() =>
                {
                    var dialog = host.OwnedWindows.OfType<Window>().Single(window => window.IsVisible);
                    try
                    {
                        Assert.AreEqual("Какое описание использовать?", Find<TextBlock>(dialog, "Screenwriter.MergeQuestion").Text);
                        var buttons = ScenarioNavigationTests.LogicalDescendants(dialog).OfType<Button>().ToArray();
                        CollectionAssert.AreEqual(new[] { "Взять А", "Взять Б", "Соединить оба" },
                            buttons.Select(button => button.Content.ToString()).ToArray());
                        if (selection is null) dialog.Close();
                        else Find<Button>(dialog, "Screenwriter." + selection).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception error) { issue = error; dialog.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Find<Button>(editor, "Screenwriter.MergePrevious.3").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (issue is not null) throw new InvalidOperationException("The scene merge dialog did not match the agreed choices.", issue);
            }

            Button RowButton(string id) => ScenarioNavigationTests.LogicalDescendants(editor).OfType<Button>()
                .First(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "SongClip." + id);
        }
        finally { host.Close(); }
    });
}
