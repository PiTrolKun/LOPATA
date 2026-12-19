using System.Text.Json;
using AIHub.Services;
using AIHub.Services.ExternalAgents;

namespace AIHub.Tests;

[TestClass]
public sealed class ExternalAgentSoundWorkshopTests
{
    private const string Scenario = ScenarioNavigationCatalog.SoundWorkshop;

    [TestMethod]
    public async Task AgentSeesWorkshopControlsAndStoresOnlyANewNamedPreset()
    {
        using var temp = new MusicProjectTests.Files();
        var args = JsonSerializer.SerializeToElement(new { scenario = Scenario });
        var description = JsonSerializer.SerializeToElement(
            await AgentTools.CallAsync("project_instructions", args), AgentProtocol.Json);
        var schema = description.GetProperty("dataSchema").GetProperty("properties");
        var effects = schema.GetProperty("effects");
        var items = effects.GetProperty("items");
        Assert.AreEqual(SoundTool.All.Length, effects.GetProperty("maxItems").GetInt32());
        CollectionAssert.AreEquivalent(SoundTool.All.Select(t => t.Id).ToArray(),
            items.GetProperty("properties").GetProperty("id").GetProperty("enum").EnumerateArray()
                .Select(x => x.GetString()!).ToArray());
        var ranges = items.GetProperty("oneOf").EnumerateArray().Select(x => x.GetProperty("properties")).ToArray();
        foreach (var tool in SoundTool.All) {
            var value = ranges.Single(r => r.GetProperty("id").GetProperty("enum").EnumerateArray()
                .Any(x => x.GetString() == tool.Id)).GetProperty("value");
            Assert.AreEqual(tool.Min, value.GetProperty("minimum").GetDouble());
            Assert.AreEqual(tool.Max, value.GetProperty("maximum").GetDouble());
            Assert.AreEqual(tool.Step, value.GetProperty("multipleOf").GetDouble());
        }
        var data = JsonSerializer.SerializeToElement(new {
            title = "Тёплый голос", effects = new object[] {
                new { id = "tune", value = 32, speed = 41, key = 16, locked = true },
                new { id = "gain", value = -1.5, enabled = false }
            }
        });
        var response = JsonSerializer.SerializeToElement(AgentProjects.Create(Scenario, data, temp.Root));
        Assert.AreEqual("external_agent", response.GetProperty("origin").GetString());
        Assert.IsFalse(response.TryGetProperty("path", out _));
        var preset = SoundWorkshopStore.List<SoundPreset>(out var errors, temp.Root).Single();
        Assert.AreEqual(0, errors);
        Assert.IsTrue(preset.ExternalAgentProject);
        Assert.AreEqual("Тёплый голос", preset.Name);
        CollectionAssert.AreEqual(new[] { new SoundEffect("tune", 32, 41, 16, Locked: true),
            new SoundEffect("gain", -1.5, Enabled: false) }, preset.Effects);
        Assert.AreEqual(0, SoundWorkshopStore.List<SoundProject>(out _, temp.Root).Count);
        var duplicate = JsonSerializer.SerializeToElement(new {
            title = "ТЁПЛЫЙ ГОЛОС", effects = new[] { new { id = "gain", value = 9 } }
        });
        Assert.Throws<InvalidDataException>(() => AgentProjects.Create(Scenario, duplicate, temp.Root));
        CollectionAssert.AreEqual(preset.Effects, SoundWorkshopStore.List<SoundPreset>(out _, temp.Root).Single().Effects);
    }

    [TestMethod]
    public void AgentPreservesRhythmMainsAndCustomNotesWhenReopeningPreset()
    {
        using var temp = new MusicProjectTests.Files();
        var data = JsonSerializer.SerializeToElement(new {
            title = "Радио с эхом", effects = new object[] {
                new { id = "hum", value = 96, mainsHz = 60 },
                new { id = "tune", value = 82, notes = new[]{0, 4, 7} },
                new { id = "vibrato", value = 30.005, speed = 149.005 },
                new { id = "radio", value = 80 },
                new { id = "pingpong", value = 158.005, bpm = 296.005, beats = .5 },
                new { id = "pitch", value = 1.005 }
            }
        });
        AgentProjects.Create(Scenario, data, temp.Root);
        var preset = SoundWorkshopStore.List<SoundPreset>(out int errors, temp.Root).Single();
        Assert.AreEqual(0, errors);
        Assert.AreEqual(60, preset.Effects[0].MainsHz);
        Assert.AreEqual(4096+1+16+128, preset.Effects[1].Key);
        Assert.AreEqual(30.005, preset.Effects[2].Value);
        Assert.AreEqual(149.005, preset.Effects[2].Speed);
        Assert.AreEqual(296.005, preset.Effects[4].Bpm);
        Assert.AreEqual(1.005, preset.Effects[5].Value);
        Assert.AreEqual(.5, preset.Effects[4].Period);
    }

    [TestMethod]
    public void AgentRejectsInvalidOrExecutablePresetDataBeforeWriting()
    {
        using var temp = new MusicProjectTests.Files();
        foreach (var effects in new[] {
            "[]", "[null]", """[{"id":"unknown","value":2}]""",
            """[{"id":"gain","value":24.001}]""", """[{"id":"pitch","value":1.0001}]""",
            """[{"id":"pitch","value":-24.001}]""", """[{"id":"vibrato","value":10,"speed":200.001}]""",
            """[{"id":"tremolo","value":100,"bpm":100.0001}]""",
            """[{"id":"pitch","value":1,"key":0}]""", """[{"id":"tune","value":1,"speed":101}]""",
            """[{"id":"hum","value":20,"mainsHz":51}]""", """[{"id":"rasp","value":20,"mainsHz":60}]""",
            """[{"id":"tune","value":20,"notes":[]}]""", """[{"id":"gain","value":1,"notes":[2]}]""",
            """[{"id":"tune","value":20,"key":3,"notes":[1]}]""", """[{"id":"harmony","value":1,"notes":[2,2]}]""",
            """[{"id":"tune","value":20,"notes":[12]}]""", """[{"id":"flanger","value":1,"bpm":19}]""",
            """[{"id":"pingpong","value":20,"beats":2}]""", """[{"id":"radio","value":1,"bpm":123}]""",
            """[{"id":"harmony","value":1,"key":24}]""", """[{"id":"echo","value":2},{"id":"echo","value":3}]"""
        }) {
            using var json = JsonDocument.Parse($$"""{"title":"Test","effects":{{effects}}}""");
            Assert.Throws<InvalidDataException>(() => AgentProjects.Create(Scenario, json.RootElement, temp.Root));
        }
        foreach (var field in new[] { "path", "voicePath", "export", "destinationDirectory" }) {
            using var json = JsonDocument.Parse($$"""{"title":"Test","effects":[{"id":"echo","value":30}],"{{field}}":"song.wav"}""");
            Assert.Throws<JsonException>(() => AgentProjects.Create(Scenario, json.RootElement, temp.Root));
        }
        Assert.AreEqual(0, SoundWorkshopStore.List<SoundPreset>(out _, temp.Root).Count);
    }
}
