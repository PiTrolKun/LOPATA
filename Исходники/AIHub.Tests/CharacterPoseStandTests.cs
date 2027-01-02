using System.Text.Json;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass]
public sealed class CharacterPoseStandTests
{
    [TestMethod]
    [DataRow(true, 14, 3, 55.0, 0.0, 300.0, true, "")]
    [DataRow(true, 14, 3, 55.1, 1.0, 100.0, true, "")]
    [DataRow(true, 13, 3, 55.0, 0.0, 300.0, true, "pose.rings")]
    [DataRow(true, 14, 2, 55.0, 0.0, 300.0, true, "pose.rings")]
    [DataRow(true, 14, 3, 10.0, 0.0, 300.0, true, "pose.bend")]
    [DataRow(true, 14, 3, 55.0, 0.0, 0.0, true, "pose.bend")]
    [DataRow(true, 14, 3, 55.0, 1.1, 300.0, true, "pose.feet")]
    [DataRow(true, 14, 3, 55.0, 0.0, 300.0, false, "pose.lips")]
    [DataRow(false, 14, 3, 55.0, 0.0, 300.0, true, "pose.rings")]
    public void ChecksIndependentMeasurements(bool passed, int joints, int axes, double bendDegrees,
        double feetDriftMm, double headDropMm, bool lipTint, string expected)
    {
        var test = StandService.Cases.Single(c => c.Code == CharacterPoseStand.Code);
        var run = new StandRun(test, "", "", 1);
        var input = JsonSerializer.SerializeToElement(new { passed, joints, axes, bendDegrees, feetDriftMm, headDropMm, lipTint });
        if (expected.Length == 0) CharacterPoseStand.Validate(run, input);
        else Assert.AreEqual(expected, Assert.ThrowsExactly<StandFailure>(() => CharacterPoseStand.Validate(run, input)).Code);
        Assert.AreEqual((long)Math.Round(feetDriftMm * 1000), run.Metrics["feet_drift_um"]);
        Assert.AreEqual((long)Math.Round(headDropMm * 1000), run.Metrics["head_drop_um"]);
        Assert.AreEqual(lipTint ? 1L : 0L, run.Metrics["lip_tint"]);
    }
}
