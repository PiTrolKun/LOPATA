using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls.ProfessionalImages;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.ProfessionalImages;

namespace AIHub.Tests;

[TestClass]
public sealed class ProfessionalImagePromptInputTests
{
    [STATestMethod]
    public void DraftLengthTracksTheSelectedQwenProjectPrompt()
    {
        var folder = Directory.CreateTempSubdirectory("LOPATA-ProPromptInput-");
        try
        {
            var store = new ProfessionalImageStore(folder.FullName);
            var model = ProfessionalImageExecutor.Profiles[0];
            store.Create("Input meter", model);
            var view = new ProfessionalImageView(key => key, store: store);
            Assert.AreEqual(new ProfessionalImagePromptInput(ImageGenerationCatalog.DisplayName(model), 0, false), view.PromptInput);

            var notifications = 0;
            view.PromptInputChanged += () => notifications++;
            var prompt = ScenarioNavigationTests.LogicalDescendants(view).OfType<TextBox>().Single(box =>
                AutomationProperties.GetName(box) == "ProfessionalImage.Prompt");
            prompt.Text = "    одно белое окно    ";

            Assert.AreEqual(new ProfessionalImagePromptInput(ImageGenerationCatalog.DisplayName(model), "одно белое окно".Length, false),
                view.PromptInput);
            Assert.AreEqual(1, notifications);
            prompt.Text = "одно белое окно";
            Assert.AreEqual(1, notifications);
        }
        finally { folder.Delete(recursive: true); }
    }

    [TestMethod]
    public void SubmittedLengthUsesTheFinalQwenJobTextAndIgnoresOtherWorkers()
    {
        var nextModel = ProfessionalImageExecutor.Profiles[1];
        const string finalPrompt = "Remove the old object. Restore the marked region. Preserve the viewpoint.";
        var operation = new BackgroundOperationState
        {
            Title = "Qwen image generation",
            Kind = ProfessionalImageExecutor.BackgroundKind,
            Input = JsonSerializer.SerializeToElement(new { ModelId = nextModel, Prompt = finalPrompt })
        };

        Assert.AreEqual(new ProfessionalImagePromptInput(ImageGenerationCatalog.DisplayName(nextModel), finalPrompt.Length, true),
            ProfessionalImagePromptInput.ForJob(operation));
        Assert.IsNull(ProfessionalImagePromptInput.ForJob(operation with { Kind = ProfessionalObjectWork.Kind }));
        Assert.IsNull(ProfessionalImagePromptInput.ForJob(operation with
        {
            Input = JsonSerializer.SerializeToElement(new { ModelId = nextModel, Prompt = 123 })
        }));
    }
}
