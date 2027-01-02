using System.Text.Json;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass]
public sealed class CharacterContactsStandTests
{
    private static StandRun CreateRun() =>
        new(StandService.Cases.Single(c => c.Code == CharacterContactsStand.Code), "", "", 1);

    [TestMethod]
    [DataRow(true, 90.0, 0.0, 0.0, 0.0, true, true, "")]
    [DataRow(true, 89.0, 20.0, 20.0, 1.0, true, true, "")]
    [DataRow(true, 91.0, 1.125, 19.995, .125, true, true, "")]
    [DataRow(true, 88.99, 0.0, 0.0, 0.0, true, true, "contacts.bend")]
    [DataRow(true, 91.01, 0.0, 0.0, 0.0, true, true, "contacts.bend")]
    [DataRow(true, 90.0, 20.001, 0.0, 0.0, true, true, "contacts.knee")]
    [DataRow(true, 90.0, 0.0, 20.001, 0.0, true, true, "contacts.thigh")]
    [DataRow(true, 90.0, 0.0, 0.0, 1.001, true, true, "contacts.feet")]
    [DataRow(true, 90.0, 0.0, 0.0, 0.0, false, true, "contacts.protection")]
    [DataRow(true, 90.0, 0.0, 0.0, 0.0, true, false, "contacts.release")]
    [DataRow(false, 90.0, 0.0, 0.0, 0.0, true, true, "contacts.invalid")]
    public void ChecksPoseAndEachContactIndependently(bool passed, double bendDegrees, double kneeGapMm,
        double backThighGapMm, double feetDriftMm, bool locked, bool released, string expected)
    {
        var run = CreateRun();
        var data = JsonSerializer.SerializeToElement(new
        {
            passed, bendDegrees, kneeGapMm, backThighGapMm, feetDriftMm, @protected = locked, released, selection = true
        });
        if (expected.Length == 0) CharacterContactsStand.Validate(run, data);
        else Assert.AreEqual(expected, Assert.ThrowsExactly<StandFailure>(() => CharacterContactsStand.Validate(run, data)).Code);
        Assert.AreEqual((long)Math.Round(bendDegrees * 1000), run.Metrics["contacts_bend_mdeg"]);
        Assert.AreEqual((long)Math.Round(kneeGapMm * 1000), run.Metrics["contacts_knee_um"]);
        Assert.AreEqual((long)Math.Round(backThighGapMm * 1000), run.Metrics["contacts_back_thigh_um"]);
        Assert.AreEqual((long)Math.Round(feetDriftMm * 1000), run.Metrics["contacts_feet_drift_um"]);
        Assert.AreEqual(locked ? 1L : 0L, run.Metrics["contacts_protected"]);
        Assert.AreEqual(released ? 1L : 0L, run.Metrics["contacts_released"]);
    }

    [TestMethod]
    public void FailedResultSelectionFailsTheCheck()
    {
        var data = JsonSerializer.SerializeToElement(new
        {
            passed = true, bendDegrees = 90, kneeGapMm = 1, backThighGapMm = 2,
            feetDriftMm = 0, @protected = true, released = true, selection = false
        });
        var error = Assert.ThrowsExactly<StandFailure>(() => CharacterContactsStand.Validate(CreateRun(), data));
        Assert.AreEqual("contacts.selection", error.Code);
    }

    [TestMethod]
    [DataRow("kneeGapMm", "-1")]
    [DataRow("backThighGapMm", "1e500")]
    [DataRow("feetDriftMm", "false")]
    [DataRow("protected", "1")]
    [DataRow("released", "null")]
    [DataRow("passed", "null")]
    [DataRow("selection", "null")]
    public void RejectsInvalidEvidence(string property, string literal)
    {
        var input = new Dictionary<string, object>
        {
            ["passed"] = true, ["bendDegrees"] = 90, ["kneeGapMm"] = 0, ["backThighGapMm"] = 0,
            ["feetDriftMm"] = 0, ["protected"] = true, ["released"] = true, ["selection"] = true
        };
        void Reject()
        {
            var data = JsonSerializer.SerializeToElement(input);
            var failure = Assert.ThrowsExactly<StandFailure>(() => CharacterContactsStand.Validate(CreateRun(), data));
            Assert.AreEqual("contacts.invalid", failure.Code);
        }
        input.Remove(property);
        Reject();
        input[property] = JsonSerializer.Deserialize<JsonElement>(literal);
        Reject();
    }
}
