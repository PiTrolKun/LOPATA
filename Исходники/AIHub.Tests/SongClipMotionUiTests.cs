using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipMotionUiTests
{
    [TestMethod]
    public void OldAttemptKeepsItsGlitchframeIdentityAndNewMotionDefaults()
    {
        var old = JsonSerializer.Deserialize<SongClipAttempt>("""
            {"Id":"old","ProjectId":"project","Song":"song.wav","Reference":"","Name":"old","Lyrics":"","Timings":"","Settings":{},"ModelsRoot":"root","Connections":4}
            """)!;
        Assert.AreEqual("glitchframe", old.Model);
        Assert.AreEqual(243, old.Settings.Motion.RawFrames);
        Assert.AreEqual(39, old.Settings.Motion.ContextFrames);
        Assert.AreEqual(20, old.Settings.Motion.Steps);
    }

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task OldMotionCannotStartAndDenoCanBeChosenForTheSameProject(string language) => OnUi(() =>
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var localization = new LocalizationService(); localization.Load(language);
        var project = new SongClipProject { Model = H3MusicRunner.ModelId, Name = "Existing project",
            Song = "attachments/song.wav", Lyrics = "Keep these lyrics" };
        store.Save(project);
        var control = new SongClipControl(localization.T, store);
        control.OpenProject(project.Id);
        var window = new Window { Content = control, Width = 1700, Height = 950, ShowInTaskbar = false };
        try
        {
            window.Show(); window.UpdateLayout();
            var nodes = ScenarioNavigationTests.LogicalDescendants(control).ToArray();
            T Find<T>(string id) where T : DependencyObject => nodes.OfType<T>()
                .Single(n => AutomationProperties.GetAutomationId(n) == "SongClip." + id);
            var model = Find<Button>("Model");
            Assert.IsFalse(Find<ComboBox>("MotionSize").IsVisible);
            Assert.IsFalse(Find<Button>("Generate").IsEnabled);
            Assert.AreEqual(localization.T("SongClip.RetiredModelLabel"), ((TextBlock)model.Content).Text);
            Assert.IsFalse(control.SelectVariant("motion"));
            Assert.IsTrue(control.SelectVariant(SongClipDeno.Mode));
            Assert.IsTrue(Find<Button>("Generate").IsEnabled);
            var saved = store.List().Single();
            Assert.AreEqual(project.Id, saved.Id);
            Assert.AreEqual(project.Lyrics, saved.Lyrics);
            Assert.AreEqual(SongClipDeno.Mode, saved.Settings.Motion.Mode);
        }
        finally { window.Close(); }
    });

    private static Task OnUi(Action action)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                action(); done.SetResult();
            }
            catch (Exception error) { done.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return done.Task;
    }
}
