using System.Text.Json;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.VideoEditor;

namespace AIHub.Tests;

[TestClass]
public sealed class AgentModelPlanTests
{
    [TestMethod]
    public void WorkshopPresetDoesNotOfferModelDownloads()
    {
        const string scenario = ScenarioNavigationCatalog.SoundWorkshop;
        var description = JsonSerializer.SerializeToElement(AgentProjects.Describe(scenario), AgentProtocol.Json);
        Assert.AreEqual(0, description.GetProperty("modelOperations").GetArrayLength());
        Assert.IsFalse(AgentModelPlan.Operations.ContainsKey(scenario));
    }

    [TestMethod]
    public void EveryScenarioWithANativeModelDownloadPublishesOperations()
    {
        var projects = JsonSerializer.SerializeToElement(AgentProjects.List()).EnumerateArray()
            .Select(p => p.GetProperty("scenario").GetString()!)
            .Where(id => id is not (ScenarioNavigationCatalog.CharacterKnowledge
                or ScenarioNavigationCatalog.NeuroConstructor or ScenarioNavigationCatalog.VideoConverter
                or ScenarioNavigationCatalog.SoundWorkshop))
            .Order().ToArray();
        var published = AgentModelPlan.Operations.Keys.Order().ToArray();
        CollectionAssert.AreEqual(projects, published,
            $"Missing operations for: {string.Join(", ", projects.Except(published))}. " +
            $"Unexpected operations for: {string.Join(", ", published.Except(projects))}.");
        foreach (var (id, operations) in AgentModelPlan.Operations)
        {
            Assert.IsTrue(operations.Length > 0, id);
            Assert.AreEqual(operations.Length, operations.Distinct(StringComparer.Ordinal).Count(), id);
            foreach (var operation in operations) AgentModelPlan.Validate(id, operation);
        }
    }

    [TestMethod]
    public void MusicAndSpeechOnlyPublishModelsAvailableInTheNativePicker()
    {
        var music = MusicModelSelectionCatalog.Cards.SelectMany(model => model.Variants)
            .Where(v => v.Connected).Select(v => MusicModelVariants.Normalize(v.Id))
            .Append(MusicHybridCatalog.Variation)
            .Concat(MusicFtwCatalog.Variations.Where(id => MusicModelSelectionCatalog.CanOpen(MusicFtwCatalog.SelectionId, id)))
            .Distinct().Order().ToArray();
        CollectionAssert.Contains(music, MusicFlashCatalog.Variation);
        CollectionAssert.DoesNotContain(music, MusicAceCatalog.Variation);
        CollectionAssert.AreEqual(music, AgentModelPlan.Operations[ScenarioNavigationCatalog.Music].Order().ToArray());
        var voices = VideoNarratorCatalog.Models.Where(v => v.Blocked is null).Select(v => "speech/" + v.Id).Order().ToArray();
        foreach (var scenario in new[] { ScenarioNavigationCatalog.SpeechAssets, ScenarioNavigationCatalog.OfficeEditor, ScenarioNavigationCatalog.VideoEditor })
            CollectionAssert.AreEqual(voices, AgentModelPlan.Operations[scenario].Where(op => op.StartsWith("speech/")).Order().ToArray());
    }
}
