using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    [DataRow("ru", true)]
    [DataRow("en", false)]
    public Task GenerationInspectionUsesTheRunningAttemptAndClosesWhenItStops(string language, bool success) => OnUi(async () =>
    {
        using var fixture = new Fixture(language);
        using var lifetime = new CancellationTokenSource();
        var project = fixture.Project();
        project.Settings = SongClipProject.DefaultDenoSettings() with { Prompt = "" };
        var refs = new SongClipReference[]
        {
            new("attachments/performer.png", "performer", "The singer"),
            new("attachments/sword.png", "object", LongText("Sword reference"))
        };
        var shots = new SongClipMontageShot[]
        {
            new(1, 0, 3, "A shot", [], "fresh", false, [], "wide", "eye_level") { SceneAcceleration = new(true, "manual") },
            new(2, 3, 3, "The next shot", [], "fresh", false, [], "wide", "eye_level") { SceneAcceleration = new(false, "manual") }
        };
        var settings = project.Settings with
        {
            Deno = new() { Quality = DenoQuality.Primary | DenoQuality.Kandinsky,
                Turbo = true, SituationalTurbo = true, LipSync = SongClipLipSync.Enhanced }
        };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, project.Song, refs[0].File, project.Name,
            LongText("Song line"), LongText("[00:02.00] Timed line"), settings, "", 1)
        {
            Model = project.Model, PlanningVersion = 1, DenoRevision = 1, References = refs,
            ApprovedScript = new(new(), new() { Shots = shots }, "test-binding", [])
        };
        fixture.Store.EnsureAttemptSnapshot(attempt);
        project.PendingAttemptId = attempt.Id;
        fixture.Store.Save(project);
        var control = fixture.Control(project);
        var controller = new BackgroundOperationController(new(fixture.File("background/operation.json")));
        ApplicationBackgroundOperations.Current = controller;
        control.Configure(fixture.Localize.T, "", 1);
        var host = Host(control, dark: language == "ru", 1340, 820);
        var settingsButton = Find<Button>(control, "GenerationSettings");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resumed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var snapshot = Path.Combine(fixture.Store.Folder(project.Id), "attempts", attempt.Id, "snapshot.json");
        var before = File.ReadAllText(snapshot);
        Task<int>? running = null;
        try
        {
            host.Show();
            Flush(host);
            Assert.AreEqual(Visibility.Collapsed, settingsButton.Visibility);
            Assert.IsFalse(Find<TextBox>(control, "Lyrics").IsReadOnly);

            // Present the saved attempt with the real background controller and a worker held at a checkpoint.
            typeof(SongClipControl).GetField("_busy", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(control, true);
            typeof(SongClipControl).GetMethod("ShowGenerationInputs", BindingFlags.Instance | BindingFlags.NonPublic)!
                .Invoke(control, [attempt]);
            Assert.AreEqual(Visibility.Collapsed, settingsButton.Visibility);
            running = controller.RunAsync(new BackgroundOperationState
            {
                Kind = H3MusicRunner.Kind, Title = project.Name, Project = project.Id,
                Input = JsonSerializer.SerializeToElement(attempt)
            }, async token =>
            {
                if (!entered.TrySetResult()) resumed.TrySetResult();
                await finish.Task.WaitAsync(token);
                if (!success) throw new InvalidOperationException("Test render failure");
                return 1;
            }, () => Task.CompletedTask, lifetime.Token);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Flush(host);
            Assert.IsTrue(settingsButton.IsVisible);
            Assert.AreEqual("?", settingsButton.Content);
            Assert.AreEqual(fixture.Localize.T("SongClip.GenerationSettings"), settingsButton.ToolTip);
            var buttonBounds = settingsButton.TransformToAncestor(control).TransformBounds(new Rect(settingsButton.RenderSize));
            Assert.IsTrue(buttonBounds.Right > control.ActualWidth - 20);
            Assert.IsTrue(buttonBounds.Bottom > control.ActualHeight - 14);

            var lyrics = Find<TextBox>(control, "Lyrics");
            var timings = Find<TextBox>(control, "Timings");
            var role = Find<TextBox>(control, "ReferenceRole");
            var selector = Find<ComboBox>(control, "ReferenceSelection");
            Assert.AreEqual(attempt.Lyrics, lyrics.Text);
            Assert.AreEqual(attempt.Timings, timings.Text);
            Assert.AreEqual(refs[0].Description, role.Text);
            Assert.IsTrue(selector.IsEnabled);
            selector.SelectedIndex = 1;
            Assert.AreEqual(refs[1].Description, role.Text);
            var kind = Find<ComboBox>(control, "ReferenceKind");
            Assert.AreEqual("object", ((ComboBoxItem)kind.SelectedItem).Tag);
            Assert.IsFalse(kind.IsEnabled);
            foreach (var box in new[] { lyrics, timings, role })
            {
                Assert.IsTrue(box.IsEnabled && box.IsReadOnly);
                AssertCanScroll(box, host);
            }
            Assert.IsTrue(control.Checkpoint());
            Assert.AreEqual(project.Lyrics, fixture.Store.Load(project.Id).Lyrics);
            Assert.IsNull(fixture.Store.Load(project.Id).References);

            var window = OpenSummary();
            var summary = Find<TextBox>(window, "GenerationSettings.Summary");
            Assert.IsTrue(summary.IsReadOnly && host.IsEnabled);
            string T(string key) => fixture.Localize.T(key);
            StringAssert.Contains(summary.Text, T("SongClip.DenoTurboSituational"));
            StringAssert.Contains(summary.Text, T("SongClip.LipSync.enhanced"));
            StringAssert.Contains(summary.Text, $"{T("DenoQuality.Kandinsky")} · {T("SongClip.GenerationSettings.On")}");
            StringAssert.Contains(summary.Text, $"{T("DenoQuality.Motion")} · {T("SongClip.GenerationSettings.Off")}");
            StringAssert.Contains(summary.Text, $"{T("SongClip.SceneTurbo")} · 1");
            StringAssert.Contains(summary.Text, $"{T("SongClip.DenoSceneAccelerated")} · 2");

            await controller.PauseAsync().WaitAsync(TimeSpan.FromSeconds(5));
            Flush(host);
            Assert.AreEqual(BackgroundOperationPhase.Paused, controller.State?.Phase);
            Assert.AreEqual(Visibility.Collapsed, settingsButton.Visibility);
            Assert.IsFalse(window.IsVisible);
            await controller.ResumeAsync(lifetime.Token);
            // ResumeAsync signals the parked worker. Wait until it has actually resumed.
            await resumed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Flush(host);
            Assert.IsTrue(settingsButton.IsVisible);
            var reopened = OpenSummary();
            Assert.AreEqual(summary.Text, Find<TextBox>(reopened, "GenerationSettings.Summary").Text);

            finish.SetResult();
            if (success) Assert.AreEqual(1, await running);
            else await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await running);
            Flush(host);
            Assert.AreEqual(Visibility.Collapsed, settingsButton.Visibility);
            Assert.IsFalse(reopened.IsVisible);
            Assert.AreEqual(before, File.ReadAllText(snapshot));
        }
        finally
        {
            lifetime.Cancel();
            if (running is not null)
                try { await running; } catch (Exception error) when (error is OperationCanceledException or InvalidOperationException) { }
            host.Close();
        }

        Window OpenSummary()
        {
            settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Flush(host);
            return host.OwnedWindows.OfType<Window>().Single(window =>
                window.IsVisible && AutomationProperties.GetAutomationId(window) == "SongClip.GenerationSettings.Window");
        }
    });

    private static string LongText(string prefix) => string.Join("\n", Enumerable.Range(1, 80).Select(line => $"{prefix} {line}"));

    private static void AssertCanScroll(TextBox box, Window host)
    {
        Flush(host);
        var scroll = (ScrollViewer)box.Template.FindName("PART_ContentHost", box);
        var bar = (ScrollBar)scroll.Template.FindName("PART_VerticalScrollBar", scroll);
        Assert.IsTrue(bar.IsVisible && bar.Maximum > 0);
        scroll.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
            { RoutedEvent = Mouse.MouseWheelEvent });
        Flush(host);
        Assert.IsTrue(scroll.VerticalOffset > 0);
    }
}
