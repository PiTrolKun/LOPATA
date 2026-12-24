using System.Text.Json;
using AIHub.Services;
using AIHub.Services.CharacterCards;
using AIHub.Services.ExternalAgents;
using AIHub.Services.VisualScenario;

namespace AIHub.Tests;

[TestClass]
public sealed class CharacterCardDraftTests
{
    private const string Scenario = ScenarioNavigationCatalog.CharacterCards;
    private const string Name = "Вера Соколова";
    private string _root = null!;

    [TestInitialize]
    public void Initialize() => _root = Directory.CreateTempSubdirectory("lopata-card-drafts-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_root, true);

    private JsonElement Create(object input) => JsonSerializer.SerializeToElement(
        AgentProjects.Create(Scenario, JsonSerializer.SerializeToElement(input), _root), AgentProtocol.Json);

    [TestMethod]
    public void SchemaAdvertisesOnlyTheFormAndTheTwoNativeModelOperations()
    {
        var details = JsonSerializer.SerializeToElement(AgentProjects.Describe(Scenario), AgentProtocol.Json);
        var schema = details.GetProperty("dataSchema");
        var fields = schema.GetProperty("properties");
        CollectionAssert.AreEquivalent(new[] { "title", "age", "gender", "beige" }, fields.EnumerateObject().Select(f => f.Name).ToArray());
        CollectionAssert.AreEquivalent(new[] { "title", "age" }, schema.GetProperty("required").EnumerateArray().Select(f => f.GetString()).ToArray());
        Assert.AreEqual(1d, fields.GetProperty("age").GetProperty("minimum").GetDouble());
        Assert.AreEqual(999d, fields.GetProperty("age").GetProperty("maximum").GetDouble());
        Assert.AreEqual("female", fields.GetProperty("gender").GetProperty("default").GetString());
        CollectionAssert.AreEquivalent(new[] { "female", "male" },
            fields.GetProperty("gender").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray());
        StringAssert.Contains(fields.GetProperty("beige").GetProperty("description").GetString()!, "Defaults on for male and off for female");
        CollectionAssert.AreEquivalent(new[] { "advisor/" + VisualComponents.Gemma, "artist/" + VisualComponents.Realism },
            details.GetProperty("modelOperations").EnumerateArray().Select(op => op.GetString()).ToArray());
        Assert.Throws<ArgumentException>(() => AgentModelPlan.Validate(Scenario, "artist/" + VisualComponents.Base));
    }

    [TestMethod]
    [DataRow(1, false, true)]
    [DataRow(17, false, true)]
    [DataRow(18, false, false)]
    [DataRow(999, true, true)]
    public void OnlyDraftValuesAreStoredAndJuniorOutfitsAreEnforced(int age, bool beige, bool expected)
    {
        var response = Create(new { title = Name, age, beige });
        Assert.AreEqual("external_agent", response.GetProperty("origin").GetString());
        Assert.IsFalse(response.TryGetProperty("path", out _));
        var draft = CardDrafts.List(_root).Single();
        Assert.IsTrue(draft.ExternalAgentProject);
        Assert.AreEqual(CardGender.Female, draft.Gender);
        Assert.AreEqual(response.GetProperty("projectId").GetString(), draft.Id);
        Assert.AreEqual((Name, age, expected), (draft.Name, draft.Age, draft.Beige));
        Assert.IsEmpty(new CardStore(_root).List());
        var file = Directory.GetFileSystemEntries(_root).Single();
        Assert.AreEqual(draft.Id + ".json", Path.GetFileName(file));
        using var entry = JsonDocument.Parse(File.ReadAllBytes(file));
        var receipt = entry.RootElement.GetProperty("Provenance");
        Assert.AreEqual("LOPATA", receipt.GetProperty("Program").GetString());
        Assert.AreEqual(0, receipt.GetProperty("Models").GetArrayLength());
    }

    [TestMethod]
    public void MaleDraftRoundTripsAndInvalidGenderIsRejected()
    {
        Assert.Throws<InvalidDataException>(() => Create(new { title = Name, age = 35, gender = "unknown" }));
        Create(new { title = "Пивун", age = 35, gender = "male" });
        var draft = CardDrafts.List(_root).Single();
        Assert.AreEqual(CardGender.Male, draft.Gender);
        Assert.IsTrue(draft.Beige);
    }

    [TestMethod]
    public void InvalidAgeNameAndAdditionalInputsCannotCreateADraft()
    {
        Assert.Throws<JsonException>(() => Create(new { title = Name }));
        Assert.Throws<InvalidDataException>(() => Create(new { title = Name, age = 0 }));
        Assert.Throws<InvalidDataException>(() => Create(new { title = Name, age = 1000 }));
        Assert.Throws<InvalidDataException>(() => Create(new { title = "../external", age = 25 }));
        Assert.Throws<InvalidDataException>(() => Create(new { title = "  ", age = 25 }));
        Assert.Throws<JsonException>(() => Create(new { title = Name, age = 25, path = _root }));
        Assert.Throws<JsonException>(() => Create(new { title = Name, age = 25, imageBase64 = "AA==" }));
        Assert.Throws<JsonException>(() => Create(new { title = Name, age = 25, projectDirectory = _root }));
        Assert.Throws<JsonException>(() => Create(new { title = Name, age = 25, prompt = "start" }));
        Assert.IsEmpty(Directory.GetFileSystemEntries(_root));
    }

    [TestMethod]
    public void SameNameCreatesDistinctDraftsAndCorruptionCannotHideAValidDraft()
    {
        var first = Create(new { title = Name, age = 28 }).GetProperty("projectId").GetString();
        var second = Create(new { title = Name, age = 34 }).GetProperty("projectId").GetString();
        Assert.AreNotEqual(first, second);
        Assert.HasCount(2, CardDrafts.List(_root));
        File.WriteAllText(Path.Combine(_root, first + ".json"), "{");
        File.Copy(Path.Combine(_root, second + ".json"), Path.Combine(_root, $"{Guid.NewGuid():N}.json"));
        var item = CardDrafts.List(_root).Single();
        Assert.AreEqual(second, item.Id);
        Assert.IsFalse(item.Beige);
    }
}
