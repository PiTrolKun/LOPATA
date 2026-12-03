using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.Shorts;
using AIHub.Services.VideoPreparation;

namespace AIHub.Tests;

[TestClass]
public sealed class VideoReferenceDescriptionTests
{
    [TestMethod]
    public void FindsRepeatedTextAcrossDifferentImagesAndIgnoresEmptyDescriptions()
    {
        VideoReferenceDescription[] entries = [
            new("a", "Front", " Same\tperson "),
            new("b", "Side", "same\r\nPERSON"),
            new("c", "Room", "   "),
            new("d", "Hall", ""),
            new("e", "Coat", "A coat"),
            new("e", "Coat", "A coat"),
            new("f", "Hands", "Hands holding a cup"),
            new("g", "Close-up", "hands   holding a cup")
        ];
        var groups = VideoReferenceDescriptions.Find(entries);
        Assert.HasCount(2, groups);
        CollectionAssert.AreEqual(new[] { 0, 1 }, groups[0]);
        CollectionAssert.AreEqual(new[] { 6, 7 }, groups[1]);
    }

    [TestMethod]
    public void NumberingAvoidsExistingVariantsAndIsIdempotent()
    {
        VideoReferenceDescription[] entries = [
            new("a", "Front", "Performer"),
            new("b", "Reverse", "Scene"),
            new("c", "Three-quarter", "Performer"),
            new("d", "Detail", "Performer · Variant 1"),
            new("e", "Door", "Scene")
        ];
        var result = VideoReferenceDescriptions.Split(entries, n => $"Variant {n}");
        CollectionAssert.AreEqual(new[] { "Performer · Variant 2", "Scene · Variant 3", "Performer · Variant 4",
            "Performer · Variant 1", "Scene · Variant 5" }, result.Select(entry => entry.Text).ToArray());
        CollectionAssert.AreEqual(entries.Select(e => e.ImageId).ToArray(), result.Select(e => e.ImageId).ToArray());
        Assert.HasCount(0, VideoReferenceDescriptions.Find(result));
        CollectionAssert.AreEqual(result, VideoReferenceDescriptions.Split(result, n => $"Variant {n}"));
    }

    [TestMethod]
    public void DescriptionShortUsesLabelsInTheActualVideoPrompt()
    {
        var text = ShortsJob.Describe("She enters the shop.", 3, [
            new("first.png", "Same performer · Variant 1"),
            new("second.png", "Same performer · Variant 2"),
            new("third.png")
        ]);
        StringAssert.Contains(text, "Reference image 1: Same performer · Variant 1");
        StringAssert.Contains(text, "Reference image 2: Same performer · Variant 2");
        StringAssert.Contains(text, "Reference image 3 depicts character 3");
    }

    [TestMethod]
    [DataRow("Automatic", true)]
    [DataRow("Manual", true)]
    [DataRow("Automatic", false)]
    public Task DesktopDialogAppliesTheChosenDescriptionsOrCancels(string choice, bool confirm) =>
        ScenarioNavigationTests.Sta(() =>
        {
            var shell = new Window { Width = 1, Height = 1, Opacity = 0, ShowInTaskbar = false };
            shell.Show();
            try
            {
                VideoReferenceDescription[] entries = [new("front", "Front", "Same person"), new("side", "Side", "Same person")];
                Exception? failure = null;
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
                {
                    var dialog = shell.OwnedWindows.Cast<Window>().Single();
                    try
                    {
                        var controls = ScenarioNavigationTests.LogicalDescendants(dialog).ToArray();
                        void Click(string key)
                        {
                            var button = controls.OfType<System.Windows.Controls.Button>()
                                .Single(item => AutomationProperties.GetAutomationId(item) == "VideoRefCheck." + key);
                            button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        }
                        Click(choice);
                        if (!confirm) { dialog.Close(); return; }
                        if (choice == "Manual")
                            controls.OfType<System.Windows.Controls.TextBox>().Last().Text = "Same person viewed from the side";
                        Click("Apply");
                    }
                    catch (Exception error) { failure = error; }
                    finally { if (dialog.IsVisible) dialog.Close(); }
                }));
                var result = VideoReferenceDescriptionsWindow.Resolve(shell, key =>
                    key == "VideoRefCheck.Variant" ? "Variant {0}" : key, entries);
                if (failure is not null) throw failure;
                if (confirm)
                {
                    Assert.IsNotNull(result);
                    Assert.HasCount(0, VideoReferenceDescriptions.Find(result));
                    CollectionAssert.AreEqual(new[] { "front", "side" }, result.Select(item => item.ImageId).ToArray());
                }
                else Assert.IsNull(result);
                CollectionAssert.AreEqual(new[] { "Same person", "Same person" }, entries.Select(item => item.Text).ToArray());
            }
            finally { shell.Close(); }
        });

    [TestMethod]
    public void AgentListsConflictingReferencesAndSavesAnExplicitSplit()
    {
        var dir = Directory.CreateTempSubdirectory("lopata-ref-descriptions-");
        try
        {
            var schema = JsonSerializer.SerializeToElement(AgentProjects.Describe(ScenarioNavigationCatalog.VideoGeneration), AgentProtocol.Json);
            Assert.AreEqual("boolean", schema.GetProperty("dataSchema").GetProperty("properties")
                .GetProperty("splitReferenceDescriptions").GetProperty("type").GetString());
            const string draft = """
                {"title":"Draft","idea":"A musician walks into a studio.",
                "references":[{"name":"Front","description":"The same performer","prompt":"A front view."},
                {"name":"Side","description":"The same performer","prompt":"A side view."}]}
                """;
            var error = Assert.ThrowsExactly<InvalidDataException>(() =>
                AgentProjects.Create(ScenarioNavigationCatalog.VideoGeneration, JsonSerializer.Deserialize<JsonElement>(draft), dir.FullName));
            StringAssert.Contains(error.Message, "#1 Front, #2 Side");
            Assert.IsFalse(dir.EnumerateFileSystemInfos().Any());
            var approved = JsonSerializer.Deserialize<JsonElement>(draft.Replace("\"references\"", "\"splitReferenceDescriptions\":true,\"references\""));
            var result = JsonSerializer.SerializeToElement(
                AgentProjects.Create(ScenarioNavigationCatalog.VideoGeneration, approved, dir.FullName), AgentProtocol.Json);
            var project = VideoPreparationArchive.Load(result.GetProperty("path").GetString()!, Path.Combine(dir.FullName, "opened"));
            var references = VideoReferencePlans.Ensure(project).Items;
            CollectionAssert.AreEqual(new[] { "The same performer · Variant 1", "The same performer · Variant 2" },
                references.Select(entry => entry.Brief).ToArray());
        }
        finally { dir.Delete(recursive: true); }
    }
}
