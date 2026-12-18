using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipUltraMotionTests
{
    private static SongClipAttempt Attempt(string profile) =>
        new(Guid.NewGuid().ToString("N"), Guid.NewGuid().ToString("N"), "song.wav", "", "Fixture", "", "",
            SongClipProject.DefaultDenoSettings() with { Deno = SongClipUltra.Create(profile, 1920, 1080) }, "models", 4)
        { Model = H3MusicRunner.ModelId, References = [], PlanningVersion = 1, DenoRevision = 1 };

    private static SongClipMontageShot Shot(string prompt, bool visible = true) =>
        new(1, 0, 4, prompt, [], "fresh", visible, [], "medium", "eye_level");

    [TestMethod]
    [DataRow("SS12", 1)]
    [DataRow("RV91C", 1)]
    [DataRow("RG91", 0)]
    [DataRow("RV91", 0)]
    public void OnlyNewJuniorAttemptsHaveMotionPolicy(string profile, int revision)
    {
        var old = Attempt(profile);
        Assert.IsFalse(JsonSerializer.SerializeToElement(old).TryGetProperty("UltraMotionRevision", out _));
        SongClipUltra.Validate(old);
        var started = SongClipDeno.ForNewAttempt(old);
        Assert.AreEqual(revision, started.UltraMotionRevision);
        SongClipUltra.Validate(started);
        Assert.AreEqual(revision, JsonSerializer.Deserialize<SongClipAttempt>(
            JsonSerializer.Serialize(started))!.UltraMotionRevision);
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipUltra.Validate(old with { UltraMotionRevision = 9 }));
    }

    [TestMethod]
    [DataRow("The performer quickly pulls up a rope.", true)]
    [DataRow("She frantically pulls a lever.", true)]
    [DataRow("She is quickly adjusting the microphone.", true)]
    [DataRow("She rapidly sweeps her hands up to her shoulders.", true)]
    [DataRow("Исполнительница быстро поднимает руки.", true)]
    [DataRow("Камера быстро приближается, исполнительница держит руки на стойке.", false)]
    [DataRow("She sways gently, arms loose at her sides.", false)]
    [DataRow("He is playing an acoustic guitar, looking down at the strings.", false)]
    [DataRow("She sings. The camera quickly pulls back.", false)]
    [DataRow("She slowly raises both hands.", false)]
    public void GestureRequiresVisiblePerformerAndFastAction(string text, bool use)
    {
        Assert.AreEqual(use ? "hands" : "standard", SongClipUltraMotion.Choose("SS12", Shot(text)));
        Assert.AreEqual("standard", SongClipUltraMotion.Choose("SS12", Shot(text, false)));
    }

    [TestMethod]
    [DataRow("A still puddle in a forest. The camera moves slowly.", false, "calm")]
    [DataRow("He is playing an acoustic guitar.", true, "uncertain")]
    [DataRow("The camera glides forward along the road.", false, "uncertain")]
    [DataRow("She sways gently while singing.", true, "articulation")]
    [DataRow("She dances energetically.", true, "motion")]
    public void BalanceUsesAutomaticSceneRule(string text, bool visible, string action)
    {
        var shot = Shot(text, visible) with { SceneAcceleration = new(true, "manual") };
        Assert.AreEqual(action, SongClipUltraMotion.Choose("RV91C", shot));
    }

    [TestMethod]
    [DataRow("SS12", "hands", "standard")]
    [DataRow("RV91C", "motion", "calm")]
    public async Task PinnedPlanSurvivesResumeAndRejectsChangedReceipt(string profile, string action, string skip)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var attempt = SongClipDeno.ForNewAttempt(Attempt(profile));
        var (analysis, plan) = SongClipUltraBenchmark.SamplePlan(attempt);
        var gesture = plan with { Shots = [Shot("She quickly raises her hands.")] };
        JsonObject Payload() => new()
        {
            ["ultraProfile"] = profile,
            ["pins"] = new JsonObject { [SongClipUltraMotion.RevisionPin] = "1" }
        };
        Task<SongClipMontagePlan> Prepare(JsonObject payload) => H3MontageRunner.PrepareWorkerRequestAsync(
            files.Root, payload, gesture, analysis, false, true, default);
        var payload = Payload();
        var rendered = await Prepare(payload);
        Assert.AreEqual(action, payload["pins"]![SongClipUltraMotion.ActionsPin]!.GetValue<string>());
        var path = Path.Combine(files.Root, "request.json");
        var saved = File.ReadAllText(path);
        await Prepare(Payload());
        Assert.AreEqual(saved, File.ReadAllText(path));
        void Receipt(string decision) => SongClipUltraMotion.ValidateReceipt(
            JsonSerializer.SerializeToElement(new { ultraMotion = new[] { decision } }), attempt, rendered);
        Receipt(action);
        Assert.ThrowsExactly<InvalidDataException>(() => Receipt(skip));
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipUltraMotion.ValidateReceipt(
            JsonSerializer.SerializeToElement(new { }), attempt, rendered));
        payload["pins"]![SongClipUltraMotion.ActionsPin] = skip;
        File.WriteAllText(path, payload.ToJsonString());
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Prepare(Payload()));
    }
}
