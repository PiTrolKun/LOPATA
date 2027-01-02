using System.Text;
using System.Text.Json;
using AIHub.Services.Character3D;

namespace AIHub.Services.Diagnostics;

/// <summary>Validate the artist input and mask source without running an image model.</summary>
internal static class CharacterSketchStand
{
    internal const string Code = "CHAR3D-04@1";
    internal const string Fixture = """{"kind":"sketch","template":"female","bendDegrees":90,"width":1024,"height":1024}""";
    internal const string FixtureHash = "F8898D6BE3AB0E5C4979A42B1E1936AF8D5A47F00FFD86D1E6C1E7202C23A5FC";

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        run.Hash("sketch", StandRecipe.Hash(Encoding.UTF8.GetBytes(Fixture)));
        if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
        if (!CharacterStand.HasConsent(CharacterStand.ViewportIds())) run.Unavailable("sketch.license");
        run.Pass("prepare");

        run.Begin("sketch");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            JsonElement result = default;
            await ShapeProbe.VerifyViewportAsync(Fixture, limit.Token, (_, data) => result = data.Clone());
            limit.Token.ThrowIfCancellationRequested();
            run.Pass("sketch");
            run.Begin("validate");
            Validate(run, result);
            run.Pass("validate");
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        { run.Fail("sketch.timeout"); }
        catch (TimeoutException) { run.Fail("sketch.timeout"); }
        catch (Exception ex) when (ex is not StandFailure and not OperationCanceledException)
        {
            run.Metric("error_hresult", ex.HResult);
            run.Fail(run.Step == "sketch" ? "sketch.start" : "sketch.invalid");
        }
    }

    internal static void Validate(StandRun run, JsonElement result)
    {
        var width = result.GetProperty("width").GetInt32();
        var height = result.GetProperty("height").GetInt32();
        var ink = result.GetProperty("inkPixels").GetInt32();
        var white = result.GetProperty("whiteRatio").GetDouble();
        var overlap = result.GetProperty("overlap").GetDouble();
        var masked = result.GetProperty("maskedPreserved").GetBoolean();
        var passed = result.GetProperty("passed").GetBoolean();
        run.Metric("sketch_width_px", width);
        run.Metric("sketch_height_px", height);
        run.Metric("sketch_ink_px", ink);
        run.Metric("sketch_mask_preserved", masked ? 1 : 0);
        if (!double.IsFinite(white) || !double.IsFinite(overlap) ||
            white is < 0 or > 1 || overlap is < 0 or > 1) run.Fail("sketch.invalid");
        run.Metric("sketch_white_ppm", (long)Math.Round(white * 1_000_000));
        run.Metric("sketch_overlap_ppm", (long)Math.Round(overlap * 1_000_000));
        if (width != 1024 || height != 1024) run.Fail("sketch.size");
        if (ink is < 1000 or > 120000 || white is < .6 or > .999) run.Fail("sketch.ink");
        if (overlap < .6) run.Fail("sketch.overlap");
        if (!masked) run.Fail("sketch.mask");
        if (!passed) run.Fail("sketch.invalid");
    }
}
