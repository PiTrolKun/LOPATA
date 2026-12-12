using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    [TestMethod]
    public Task LipSyncDialConfirmsExplainsAndRestoresTheGentleDefault() => OnUi(() =>
    {
        using var fixture = new Fixture("ru");
        var project = fixture.Project();
        var control = fixture.Control(project);
        var toggle = Find<CheckBox>(control, "LipSyncToggle");
        Assert.AreEqual(Visibility.Collapsed, toggle.Visibility);
        Assert.IsTrue(control.SelectVariant(SongClipDeno.Mode));
        Assert.AreEqual(Visibility.Visible, toggle.Visibility);
        Assert.AreEqual(false, toggle.IsChecked);
        Assert.AreEqual(SongClipLipSync.Gentle, control.SelectStartAttempt().Settings.Deno?.LipSync);

        var host = Host(control, dark: true, 1160, 720);
        host.Show();
        void Choose(Action<Window> choose)
        {
            var interaction = Dispatcher.CurrentDispatcher.InvokeAsync(() =>
            {
                var dialog = host.OwnedWindows.Cast<Window>().Single(window =>
                    AutomationProperties.GetAutomationId(window) == "SongClip.LipSyncChoice");
                try { choose(dialog); }
                catch { dialog.Close(); throw; }
            }, DispatcherPriority.ApplicationIdle);
            toggle.IsChecked = true;
            interaction.Task.GetAwaiter().GetResult();
        }
        try
        {
            Choose(dialog => dialog.Close());
            Assert.AreEqual(false, toggle.IsChecked);
            Choose(dialog =>
            {
                Assert.IsTrue(Find<Button>(dialog, "LipSync.enhanced").IsDefault);
                var maximum = Find<Button>(dialog, "LipSync.maximum");
                StringAssert.Contains(AutomationProperties.GetHelpText(maximum), "момент склейки");
                maximum.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            var selected = fixture.Store.Load(project.Id);
            Assert.AreEqual(SongClipLipSync.Maximum, selected.Settings.Deno?.LipSync);
            Assert.AreEqual(true, Find<CheckBox>(fixture.Control(selected), "LipSyncToggle").IsChecked);
            toggle.IsChecked = false;
            Assert.AreEqual(SongClipLipSync.Gentle, fixture.Store.Load(project.Id).Settings.Deno?.LipSync);
        }
        finally { host.Close(); }
    });

    [TestMethod]
    public Task LegacyDenoSnapshotRetainsItsPinsAndNewSnapshotIncludesTheAuditedLipSyncModule() => OnUi(() =>
    {
        using var fixture = new Fixture("en");
        var control = fixture.Control(fixture.Project());
        Assert.IsTrue(control.SelectVariant(SongClipDeno.Mode));
        var fresh = control.SelectStartAttempt();
        var legacy = fresh with { Settings = fresh.Settings with { Deno = fresh.Settings.Deno! with { LipSync = null } } };
        var noMode = JsonSerializer.Deserialize<SongClipAttempt>(JsonSerializer.Serialize(legacy))!;
        Assert.IsNull(noMode.Settings.Deno?.LipSync);
        Assert.DoesNotContain(SongClipDeno.LipSyncWorker, H3MontageBinding.IdentityAdapters(noMode).Select(file => file.Path));
        Assert.AreEqual("FAFD0DD7C9B731323D3F864F87365FD7F0DA528E169F4D1CACC169ADD7715C29",
            H3MontageBinding.IdentityAdapters(noMode).Single(file => file.Path == SongClipDeno.Worker).Sha256);
        CollectionAssert.AreEqual(H3MontageBinding.AdapterFiles(deno: true).Select(file => file.Sha256).ToArray(),
            H3MontageBinding.IdentityAdapters(fresh).Select(file => file.Sha256).ToArray());
    });

    [TestMethod]
    public void AgentSchemaAndDraftUseTheSameDenoLipSyncModes()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var result = JsonSerializer.SerializeToElement(AgentProjects.Create(ScenarioNavigationCatalog.SongClip,
            JsonSerializer.Deserialize<JsonElement>("""{"title":"Lip-sync","prompt":"Singing","deno":{"lipSync":"maximum"}}"""),
            files.Root), AgentProtocol.Json);
        var saved = new SongClipStore(files.Root).Load(result.GetProperty("projectId").GetString()!);
        Assert.AreEqual(SongClipLipSync.Maximum, saved.Settings.Deno?.LipSync);
    }
}
