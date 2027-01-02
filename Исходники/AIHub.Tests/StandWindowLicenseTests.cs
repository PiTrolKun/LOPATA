using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.Character3D;
using AIHub.Services.Diagnostics;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class StandWindowLicenseTests
{
    [STATestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public void AboutOpensChecksAndOnlyExplicitReviewRequestsTheFailedTestsTerms(string language)
    {
        var labels = new LocalizationService();
        labels.Load(language);
        var owner = StandAppearanceTests.OffScreen(StandAppearanceTests.TestOwner());
        var original = ComponentLicenseGate.ConfirmAsync;
        var requests = new List<string[]>();
        var launches = 0;
        StandWindow? checks = null;
        try
        {
            ComponentLicenseGate.ConfirmAsync = (ids, _) =>
            {
                requests.Add(ids.ToArray());
                return requests.Count == 1 ? Task.FromCanceled(new CancellationToken(true)) : Task.CompletedTask;
            };
            owner.Show();
            var about = new AboutWindow(owner, "LOPATA", "test", labels.T, () => { }, () =>
            {
                checks = new StandWindow(owner, labels.T, () => { launches++; throw new InvalidOperationException(); })
                    { ShowActivated = false };
                StandAppearanceTests.OffScreen(checks).Show();
            }) { ShowActivated = false };
            StandAppearanceTests.OffScreen(about).Show();
            static T? Find<T>(Window root, string id) where T : DependencyObject =>
                ScenarioNavigationTests.LogicalDescendants(root).OfType<T>()
                    .SingleOrDefault(x => AutomationProperties.GetAutomationId(x) == "Stand." + id);
            static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var entry = Find<Button>(about, "Title")!;
            Assert.IsTrue(entry.IsVisible);
            Assert.AreEqual(labels.T("Stand.Title"), entry.Content);
            Click(entry);
            Assert.IsNotNull(checks);
            Assert.IsTrue(checks.IsVisible);
            Assert.AreEqual(entry.Content, checks.Title);
            Assert.IsNull(Find<Button>(checks, "ReviewTerms"));
            Button? FromHistory(string code, string? reason)
            {
                var previous = new StandResult(code, "old", DateTimeOffset.UtcNow, reason == null ? "passed" : "mismatch",
                    "unverified", reason, "prepare", "old.zip");
                typeof(StandWindow).GetMethod("ShowHistory", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(checks, [new[] { previous }]);
                Click(Find<Button>(checks, "History.old")!);
                return Find<Button>(checks, "ReviewTerms");
            }
            Assert.IsNull(FromHistory("AUDIO-01@1", null));
            Assert.IsNull(FromHistory("AUDIO-01@0", "audio.license"));
            Assert.IsNull(FromHistory("CLIP-02@1", "ClipLicense"));
            Assert.IsNull(FromHistory("CLIP-01@1", "audio.license"));
            Assert.IsNotNull(FromHistory("CLIP-01@1", "ClipLicense"));
            Assert.IsNotNull(FromHistory(StandService.Suite, "ClipLicense"));
            Assert.IsNotNull(FromHistory(StandService.Suite, "audio.license"));
            Assert.IsNotNull(FromHistory(StandService.LegacySuite, "audio.license"));
            Assert.IsNull(FromHistory(StandService.LegacySuite, "character.license"));
            Assert.IsNotNull(FromHistory(StandService.Suite, "character.license"));
            Assert.IsNotNull(FromHistory(StandService.PreviousSuite, "character.license"));
            Assert.IsNull(FromHistory(StandService.PreviousSuite, "fit.license"));
            Assert.IsNull(FromHistory(CharacterStand.Code, "fit.license"));
            Assert.IsNotNull(FromHistory(StandService.Suite, "fit.license"));
            Assert.IsNotNull(FromHistory(CharacterFitStand.Code, "fit.license"));
            Assert.IsNotNull(FromHistory(StandService.FitSuite, "fit.license"));
            Assert.IsNull(FromHistory(StandService.FitSuite, "pose.license"));
            Assert.IsNull(FromHistory(CharacterFitStand.Code, "pose.license"));
            Assert.IsNull(FromHistory(CharacterPoseStand.Code, "character.license"));
            Assert.IsNotNull(FromHistory(StandService.Suite, "pose.license"));
            Assert.IsNotNull(FromHistory(CharacterPoseStand.Code, "pose.license"));
            Assert.IsNotNull(FromHistory(StandService.PoseSuite, "pose.license"));
            Assert.IsNull(FromHistory(StandService.PoseSuite, "sketch.license"));
            Assert.IsNull(FromHistory(CharacterPoseStand.Code, "sketch.license"));
            Assert.IsNull(FromHistory(CharacterSketchStand.Code, "character.license"));
            Assert.IsNotNull(FromHistory(StandService.Suite, "sketch.license"));
            Assert.IsNotNull(FromHistory(CharacterSketchStand.Code, "sketch.license"));
            Assert.IsNotNull(FromHistory(StandService.SketchSuite, "sketch.license"));
            Assert.IsNull(FromHistory(StandService.SketchSuite, "contacts.license"));
            Assert.IsNull(FromHistory(CharacterSketchStand.Code, "contacts.license"));
            Assert.IsNull(FromHistory(CharacterContactsStand.Code, "character.license"));
            Assert.IsNotNull(FromHistory(StandService.Suite, "contacts.license"));
            Assert.IsNotNull(FromHistory(CharacterContactsStand.Code, "contacts.license"));
            Assert.IsNotNull(FromHistory(CharacterStand.Code, "character.license"));
            var terms = FromHistory("AUDIO-01@1", "audio.license")!;
            Assert.AreEqual(0, requests.Count);
            Assert.AreEqual(labels.T("Stand.ReviewTerms"), terms.Content);
            var message = Find<TextBlock>(checks, "Message")!;
            Click(terms);
            Assert.AreEqual(labels.T("Stand.TermsCancelled"), message.Text);
            Assert.IsTrue(terms.IsEnabled && terms.IsVisible);
            Click(terms);
            Assert.AreEqual(labels.T("Stand.TermsAccepted"), message.Text);
            Assert.AreEqual(Visibility.Collapsed, terms.Visibility);
            Assert.AreEqual(2, requests.Count);
            foreach (var request in requests) CollectionAssert.AreEqual(new[] { MusicAudioRuntime.ComponentId }, request);
            Click(FromHistory(CharacterStand.Code, "character.license")!);
            Assert.AreEqual(3, requests.Count);
            CollectionAssert.AreEqual(CharacterStand.LicenseIds(), requests[2]);
            Click(FromHistory(CharacterFitStand.Code, "fit.license")!);
            Assert.AreEqual(4, requests.Count);
            CollectionAssert.AreEqual(CharacterStand.ViewportIds(), requests[3]);
            Assert.IsFalse(requests[3].Contains(BlenderRuntime.Id));
            Click(FromHistory(CharacterPoseStand.Code, "pose.license")!);
            Assert.AreEqual(5, requests.Count);
            CollectionAssert.AreEqual(CharacterStand.ViewportIds(), requests[4]);
            Click(FromHistory(CharacterSketchStand.Code, "sketch.license")!);
            Assert.AreEqual(6, requests.Count);
            CollectionAssert.AreEqual(CharacterStand.ViewportIds(), requests[5]);
            Click(FromHistory(CharacterContactsStand.Code, "contacts.license")!);
            Assert.AreEqual(7, requests.Count);
            CollectionAssert.AreEqual(CharacterStand.ViewportIds(), requests[6]);
            Assert.IsTrue(Find<Button>(checks, "Save")!.IsVisible);
            Assert.IsTrue(Find<Button>(checks, "Run")!.IsVisible);
            Assert.AreEqual(0, launches);
            checks.Close();
            about.Close();
        }
        finally
        {
            ComponentLicenseGate.ConfirmAsync = original;
            owner.Close();
        }
    }

    [TestMethod]
    public void ClipUsesTheSameModelAndRuntimeIdsWithoutWritingInputs()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var attempt = ClipStandFixture.CreateAttempt(Guid.NewGuid().ToString("N"), files.Root, 1)
            with { MaintenanceComfy = true };
        var cards = H3MontageRunner.BindingCards(attempt);
        var cuda = HardwareRuntimeCatalog.Components
            .Where(c => c.Id is HardwareRuntimeCatalog.PythonCudaId or HardwareRuntimeCatalog.PythonCuda128Id)
            .Select(c => new ComponentStatusSnapshot { Entry = c, Record = new(), IsInstalled = true, IsHealthy = true })
            .ToArray();
        Assert.AreEqual(2, cuda.Length);
        var ids = ClipStand.LicenseIds(cards, cuda);
        var expected = cards.Select(c => c.ModelArtifactId).Append("video.ffmpeg")
            .Concat(cuda.SelectMany(s => s.Entry.LicenseIds)).Distinct().ToArray();
        CollectionAssert.AreEquivalent(expected, ids);
        Assert.IsFalse(ids.Contains(MusicAudioRuntime.ComponentId));
        var catalog = System.Text.Json.JsonSerializer.Deserialize<ComponentLicenseEntry[]>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Licenses", "catalog.json")))!;
        foreach (var id in ids.Append(MusicAudioRuntime.ComponentId))
            Assert.IsTrue(catalog.Any(entry => entry.Id == id && entry.Terms.Length > 0), id);
        Assert.IsFalse(Directory.EnumerateFileSystemEntries(files.Root).Any());
    }
}
