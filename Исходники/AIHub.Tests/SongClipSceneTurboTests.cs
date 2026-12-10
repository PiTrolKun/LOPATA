using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipSceneTurboTests
{
    [TestMethod]
    [DataRow("The camera glides slowly across the room.", "wide", false, true, "calm")]
    [DataRow("Камера плавно проходит вдоль витрины.", "medium", false, true, "calm")]
    [DataRow("The camera is still while the performer dances.", "wide", true, false, "motion")]
    [DataRow("The camera drifts slowly before a sudden jump.", "wide", false, false, "motion")]
    [DataRow("A calm shot of the woman looking at the camera.", "close_up", true, false, "articulation")]
    [DataRow("Героиня поёт, камера неподвижна.", "medium", true, false, "articulation")]
    [DataRow("The view shows a cat in the room.", "wide", false, false, "uncertain")]
    public void AutomaticChoiceKeepsRegularAccelerationForMotionAndArticulation(string text, string size,
        bool performer, bool turbo, string reason)
    {
        var shot = new SongClipMontageShot(1, 0, 3, text, [], "fresh", performer, [], size, "eye_level");
        Assert.AreEqual(new SongClipSceneAcceleration(turbo, reason), SongClipSceneTurbo.Choose(shot));
    }

    [TestMethod]
    public void SavedDecisionsSurviveReopeningAndConflictingApprovalIsRejected()
    {
        var shots = new SongClipMontageShot[]
        {
            new(1, 0, 3, "The camera moves slowly.", [], "fresh", false, [], "wide", "eye_level"),
            new(2, 3, 3, "The performer sings.", [], "fresh", true, [], "close_up", "eye_level")
        };
        var original = new SongClipMontagePlan { Shots = shots };
        var frozen = SongClipSceneTurbo.Freeze(original);
        var saved = JsonSerializer.Deserialize<SongClipMontagePlan>(JsonSerializer.Serialize(frozen))!;
        CollectionAssert.AreEqual(frozen.Shots.Select(shot => shot.SceneAcceleration).ToArray(),
            SongClipSceneTurbo.Freeze(original, saved).Shots.Select(shot => shot.SceneAcceleration).ToArray());

        var edited = original with { Shots = [shots[0] with { SceneAcceleration = new(false, "manual") }, shots[1]] };
        Assert.ThrowsExactly<InvalidDataException>(() => SongClipSceneTurbo.Freeze(edited, saved));
        var legacy = JsonSerializer.Deserialize<SongClipDenoSettings>("""{"Width":1920,"Height":1080,"Turbo":true}""")!;
        Assert.IsTrue(legacy.Turbo);
        Assert.IsFalse(legacy.SituationalTurbo);
        Assert.IsFalse(JsonSerializer.Serialize(legacy).Contains("SituationalTurbo", StringComparison.Ordinal));
    }
}
