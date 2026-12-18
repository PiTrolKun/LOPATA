using System.Text.Json;
using AIHub.Services;
using AIHub.Services.ExternalAgents;

namespace AIHub.Tests;

[TestClass]
public sealed class ExternalAgentMusicDurationTests
{
    [TestMethod]
    public void MusicAgentAdvertisesAutomaticAndModelSpecificManualLimits()
    {
        var description = JsonSerializer.SerializeToElement(AgentProjects.Describe(ScenarioNavigationCatalog.Music), AgentProtocol.Json);
        var schema = description.GetProperty("dataSchema");
        Assert.IsFalse(schema.GetProperty("required").EnumerateArray().Any(field => field.ValueEquals("durationSeconds")));
        var variants = schema.GetProperty("allOf").EnumerateArray().ToDictionary(
            item => item.GetProperty("if").GetProperty("properties").GetProperty("variation").GetProperty("enum")[0].GetString()!,
            item => item.GetProperty("then").GetProperty("properties").GetProperty("durationSeconds").GetProperty("maximum").GetInt32());
        Assert.AreEqual(MusicDurationPolicy.MaximumManualSeconds(MusicStudioRuntime.Variation, AgentProjects.MusicStudioRevisionForAgent()),
            variants[MusicStudioRuntime.Variation]);
        Assert.IsFalse(variants.ContainsKey(MusicAceCatalog.Variation));
        var options = schema.GetProperty("properties").GetProperty("variation").GetProperty("enum").EnumerateArray().ToArray();
        Assert.IsFalse(options.Any(item => item.ValueEquals(MusicAceCatalog.Variation)));
        Assert.IsTrue(options.Any(item => item.ValueEquals(MusicHybridCatalog.Variation)));
        Assert.IsTrue(options.Any(item => item.ValueEquals(MusicFlashCatalog.Variation)));
        Assert.AreEqual(600, variants[MusicFlashCatalog.Variation]);
        var flash = schema.GetProperty("properties").GetProperty("flash").GetProperty("properties");
        Assert.AreEqual(300, flash.GetProperty("bpm").GetProperty("maximum").GetInt32());
        Assert.IsTrue(flash.TryGetProperty("preview", out _) && flash.TryGetProperty("generateScore", out _));
        Assert.AreEqual(600, variants[MusicDiffRhythmCatalog.Variation]);
        Assert.AreEqual(655, variants[MusicHeartMuLaCatalog.Variation]);
    }
}
