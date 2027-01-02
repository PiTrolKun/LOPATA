using System.Text.Json;
using AIHub.Services.Diagnostics;

namespace AIHub.Tests;

[TestClass]
public sealed class CharacterSketchStandTests
{
    [TestMethod]
    [DataRow(true, 1024, 1024, 30000, .9, .92, true, "")]
    [DataRow(true, 1024, 1024, 1000, .999, .6, true, "")]
    [DataRow(true, 1024, 1024, 120000, .6, 1.0, true, "")]
    [DataRow(true, 512, 1024, 30000, .9, .92, true, "sketch.size")]
    [DataRow(true, 1024, 512, 30000, .9, .92, true, "sketch.size")]
    [DataRow(true, 1024, 1024, 999, .9, .92, true, "sketch.ink")]
    [DataRow(true, 1024, 1024, 120001, .9, .92, true, "sketch.ink")]
    [DataRow(true, 1024, 1024, 30000, .5999, .92, true, "sketch.ink")]
    [DataRow(true, 1024, 1024, 30000, 1.0, .92, true, "sketch.ink")]
    [DataRow(true, 1024, 1024, 30000, .9, .5999, true, "sketch.overlap")]
    [DataRow(true, 1024, 1024, 30000, .9, 1.01, true, "sketch.invalid")]
    [DataRow(true, 1024, 1024, 30000, .9, .92, false, "sketch.mask")]
    [DataRow(false, 1024, 1024, 30000, .9, .92, true, "sketch.invalid")]
    public void ChecksSketchAndMaskIndependently(bool passed, int width, int height, int inkPixels, double whiteRatio,
        double overlap, bool maskedPreserved, string expected)
    {
        var test = StandService.Cases.Single(c => c.Code == CharacterSketchStand.Code);
        var run = new StandRun(test, "", "", 1);
        var input = JsonSerializer.SerializeToElement(new { passed, width, height, inkPixels, whiteRatio, overlap, maskedPreserved });
        if (expected.Length == 0) CharacterSketchStand.Validate(run, input);
        else Assert.AreEqual(expected, Assert.ThrowsExactly<StandFailure>(() => CharacterSketchStand.Validate(run, input)).Code);
        Assert.AreEqual((long)inkPixels, run.Metrics["sketch_ink_px"]);
        Assert.AreEqual(maskedPreserved ? 1L : 0L, run.Metrics["sketch_mask_preserved"]);
        if (expected.Length != 0) return;
        Assert.AreEqual((long)Math.Round(whiteRatio * 1_000_000), run.Metrics["sketch_white_ppm"]);
        Assert.AreEqual((long)Math.Round(overlap * 1_000_000), run.Metrics["sketch_overlap_ppm"]);
    }
}
