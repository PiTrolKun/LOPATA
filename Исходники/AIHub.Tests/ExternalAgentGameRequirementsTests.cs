using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.ExternalAgents;
using AIHub.Services.ThrowingGames;

namespace AIHub.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ExternalAgentGameRequirementsTests
{
    private const string Scenario = ScenarioNavigationCatalog.ThrowingGames;

    [TestMethod]
    public async Task GameOperationsFollowTheNativePreparationPage()
    {
        var requirements = ThrowingGamePreparation.Items(new(), 1, new DelegateModelUsageGuard(_ => true),
            () => throw new AssertFailedException("Listing requirements must not start preparation."))
            .Select(item => item.Id).ToArray();
        var info = JsonSerializer.SerializeToElement(await AgentTools.CallAsync("lopata_info",
            JsonSerializer.SerializeToElement(new { })), AgentProtocol.Json);
        var details = JsonSerializer.SerializeToElement(await AgentTools.CallAsync("project_instructions",
            JsonSerializer.SerializeToElement(new { scenario = Scenario })), AgentProtocol.Json);
        CollectionAssert.AreEquivalent(requirements, info.GetProperty("modelOperations").GetProperty(Scenario)
            .EnumerateArray().Select(i => i.GetString()).ToArray());
        CollectionAssert.AreEquivalent(requirements, details.GetProperty("modelOperations")
            .EnumerateArray().Select(i => i.GetString()).ToArray());
        CollectionAssert.Contains(requirements, "ThrowingGameTerrain");
        CollectionAssert.Contains(requirements, "ThrowingGameMusic");
        CollectionAssert.Contains(requirements, IdeogramSession.ModelId);
        AgentModelPlan.Validate(ScenarioNavigationCatalog.VisualScenario, "artist/" + IdeogramSession.ModelId);
        AgentModelPlan.Validate(ScenarioNavigationCatalog.AnimatedAssets, "artist/" + IdeogramSession.ModelId);
        Assert.Throws<ArgumentException>(() => AgentModelPlan.Validate(Scenario, "remove"));
    }

    [TestMethod]
    public async Task AnotherGamePreparationCannotTurnARunningCheckIntoADownload()
    {
        using var lifetime = new CancellationTokenSource();
        var checking = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = new List<(string, bool)>();
        var jobs = new AgentEnvironmentJobs(() => new(), () => 1, lifetime.Token,
            async (_, _, _, operation, download, _, token) =>
            {
                calls.Add((operation, download));
                checking.TrySetResult();
                await resume.Task.WaitAsync(token);
                return false;
            });
        string State(string action, string operation) =>
            JsonSerializer.SerializeToElement(jobs.Handle(new(action, Scenario, operation)), AgentProtocol.Json)
                .GetProperty("state").GetString()!;
        try
        {
            State("environment_check", "SAM");
            await checking.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.AreEqual("busy", State("environment_prepare", "ThrowingGameMusic"));
            resume.SetResult();
            Assert.IsTrue(SpinWait.SpinUntil(() => State("environment_status", "SAM") == "missing", TimeSpan.FromSeconds(5)));
            Assert.AreEqual(("SAM", false), calls.Single());
        }
        finally { lifetime.Cancel(); }
    }

#if UPDATE_STAND
    public static IEnumerable<object[]> Operations() => AgentModelPlan.Operations[Scenario].Select(id => new object[] { id });

    [TestMethod]
    [DynamicData(nameof(Operations))]
    public async Task EmptyGameModelStoreIsCheckedWithoutDownloading(string operation)
    {
        var storage = AgentProjectTestStand.Open();
        var root = storage.Models.Locations.Single().Path;
        var ready = await AgentModelPlan.PrepareAsync(storage, 1, Scenario, operation, false,
            new Progress<AIHub.Models.ManagedModelDownloadProgress>(), CancellationToken.None);
        Assert.IsFalse(ready);
        Assert.IsFalse(Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any());
    }
#endif
}
