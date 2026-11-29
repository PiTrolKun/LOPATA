using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls.ProfessionalImages;
using AIHub.Models;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImageLaunchActivityTests
{
    [STATestMethod]
    public void DisabledLaunchButtonShowsItsIndicatorWithoutChangingSize()
    {
        var folder = Directory.CreateTempSubdirectory("LOPATA-ProLaunchActivity-");
        try
        {
            var store = new ProfessionalImageStore(folder.FullName);
            store.Create("Canvas tools", ProfessionalImageExecutor.Profiles[0]);
            var view = new ProfessionalImageView(key => key, store: store);
            var generate = FindButton("ToolAction");
            var preview = FindButton("CheckResult");
            ScenarioNavigationTests.LogicalDescendants(view).OfType<TextBox>()
                .Single(input => AutomationProperties.GetName(input) == "ProfessionalImage.Prompt").Text = "A green leaf";
            generate.IsEnabled = false;
            var originalContent = generate.Content;
            var originalName = AutomationProperties.GetName(generate);
            var setter = typeof(ProfessionalImageView).GetMethod("SetLaunchActivity", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var viewport = new Rect(0, 0, 960, 590);
            Arrange();
            var originalSize = generate.RenderSize;
            Assert.IsTrue(originalSize.Width > 0 && originalSize.Height > 0);
            Assert.IsFalse(generate.IsEnabled);

            setter.Invoke(view, [generate]);
            Arrange();

            var indicator = FindIndicator(generate);
            Assert.IsNotNull(indicator);
            Assert.AreEqual(Visibility.Visible, indicator.Visibility);
            Assert.IsFalse(indicator.IsHitTestVisible);
            Assert.IsNull(FindIndicator(preview));
            Assert.AreEqual(originalName, AutomationProperties.GetName(generate));
            AssertSameSize();

            setter.Invoke(view, [null]);
            Arrange();

            Assert.IsNull(FindIndicator(generate));
            Assert.AreSame(originalContent, generate.Content);
            AssertSameSize();

            Button FindButton(string key) => ScenarioNavigationTests.LogicalDescendants(view).OfType<Button>()
                .Single(button => AutomationProperties.GetAutomationId(button) == "ProfessionalImage." + key);

            static FrameworkElement? FindIndicator(Button button) =>
                ScenarioNavigationTests.LogicalDescendants(button).OfType<FrameworkElement>()
                    .SingleOrDefault(element => AutomationProperties.GetAutomationId(element) ==
                        AutomationProperties.GetAutomationId(button) + ".BusyIndicator");

            void Arrange()
            {
                view.Measure(viewport.Size);
                view.Arrange(viewport);
                view.UpdateLayout();
            }

            void AssertSameSize()
            {
                Assert.AreEqual(originalSize.Width, generate.ActualWidth, 1d);
                Assert.AreEqual(originalSize.Height, generate.ActualHeight, 1d);
            }
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public void RunningQwenJobIdentifiesOnlyItsLaunchAction()
    {
        var generate = CreateOperation(ProfessionalImageOperation.Generate);
        var edit = CreateOperation(ProfessionalImageOperation.Edit);
        var move = CreateOperation(ProfessionalImageOperation.Edit,
            new(new(10, 20, 40, 50), new(90, 20, 40, 50), "Moved object"));

        Assert.AreEqual(JsonValueKind.Number, generate.Input.GetProperty(nameof(ProfessionalImageJob.Operation)).ValueKind);
        Assert.AreEqual("Generate", ProfessionalImageView.ActiveLaunchAction(generate));
        Assert.AreEqual("Edit", ProfessionalImageView.ActiveLaunchAction(edit));
        Assert.AreEqual("ApplyObjectPlacement", ProfessionalImageView.ActiveLaunchAction(move));
    }

    [TestMethod]
    [DataRow(BackgroundOperationPhase.Pausing)]
    [DataRow(BackgroundOperationPhase.Paused)]
    [DataRow(BackgroundOperationPhase.Waiting)]
    [DataRow(BackgroundOperationPhase.Countdown)]
    [DataRow(BackgroundOperationPhase.Completed)]
    [DataRow(BackgroundOperationPhase.Failed)]
    [DataRow(BackgroundOperationPhase.Canceled)]
    public void InactiveQwenJobDoesNotAnimateALaunchAction(BackgroundOperationPhase phase)
    {
        var operation = CreateOperation(ProfessionalImageOperation.Generate) with { Phase = phase };

        Assert.IsNull(ProfessionalImageView.ActiveLaunchAction(operation));
    }

    [TestMethod]
    public void MissingAndUnrelatedJobsDoNotAnimateALaunchAction()
    {
        var operation = CreateOperation(ProfessionalImageOperation.Generate);

        Assert.IsNull(ProfessionalImageView.ActiveLaunchAction(null));
        Assert.IsNull(ProfessionalImageView.ActiveLaunchAction(operation with { Kind = ProfessionalObjectWork.Kind }));
        Assert.IsNull(ProfessionalImageView.ActiveLaunchAction(operation with { Kind = "image-generation" }));
    }

    private static BackgroundOperationState CreateOperation(
        ProfessionalImageOperation operation, ProfessionalImageMove? move = null)
    {
        var job = new ProfessionalImageJob(
            Guid.NewGuid().ToString("N"), "test-project", @"C:\TestProject", operation,
            ProfessionalImageExecutor.Profiles[0], "Paint a blue vase.", 1024, 1024, 5, [],
            EngineSetId: "002", SubmittedAt: DateTimeOffset.UtcNow, ObjectMove: move);

        return new()
        {
            Id = job.Id,
            Kind = ProfessionalImageExecutor.BackgroundKind,
            Title = "Professional generator",
            Project = job.ProjectFolder,
            Input = JsonSerializer.SerializeToElement(job)
        };
    }
}
