using System.Text.Json;
using AIHub.Services.Character3D;

namespace AIHub.Services.Diagnostics;

/// <summary>Three synthetic silhouettes measured by the same viewport and fitting code as the editor.</summary>
internal static class CharacterFitStand
{
    internal const string Code = "CHAR3D-02@1";
    internal const string SheetHash = "38484A767854CC4CE7F16FC387E73FA965844BF10B4F70CB59D9F84AE2E5CC02";

    // Independent dimensions in the 900 x 560 reference raster. Full height 500 px.
    private static readonly (string Key, int Width, bool Profile)[] Sections =
    [
        ("shoulders",142,false), ("chest",100,false), ("waist",92,false),
        ("hips",130,false), ("chestDepth",96,true), ("depth",82,true)
    ];

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        if (!CharacterStand.HasConsent(CharacterStand.ViewportIds())) run.Unavailable("fit.license");
        run.Pass("prepare");
        run.Begin("fit");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            JsonElement result = default;
            await ShapeProbe.VerifyViewportAsync("""{"kind":"fit"}""", limit.Token, (_, data) => result = data.Clone());
            limit.Token.ThrowIfCancellationRequested();
            run.Hash("rgba", result.GetProperty("hash").GetString() ?? "");
            if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
            run.Pass("fit");
            run.Begin("validate");
            Validate(run, result);
            run.Pass("validate");
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        { run.Fail("fit.timeout"); }
        catch (TimeoutException) { run.Fail("fit.timeout"); }
        catch (Exception ex) when (ex is not StandFailure and not OperationCanceledException)
        {
            run.Metric("error_hresult", ex.HResult);
            run.Fail(run.Step == "fit" ? "fit.start" : "fit.invalid");
        }
    }

    internal static void Validate(StandRun run, JsonElement result)
    {
        var frames = result.GetProperty("samples");
        int views = result.GetProperty("views").GetInt32(), conflicts = result.GetProperty("conflicts").GetInt32();
        run.Metric("views", views);
        run.Metric("conflicts", conflicts);
        if (views != 3 || frames.GetArrayLength() != 3 || conflicts != 0) run.Fail("fit.contour");
        var goals = result.GetProperty("goals");
        double Size(string phase, string key)
        {
            var n = result.GetProperty(phase).GetProperty(key).GetDouble();
            if (n is not (> 0 and < 10)) run.Fail("fit.invalid");
            run.Metric(key + "_" + phase + "_um", (long)Math.Round(n * 1_000_000));
            return n;
        }
        var h0 = Size("before", "height");
        var h1 = Size("after", "height");
        double initial = 0, final = 0;
        var moved = 0;
        foreach (var (key, width, profile) in Sections)
        {
            for (var i = 0; i < 3; i++)
            {
                if ((i == 1) != profile) continue;
                if (!frames[i].GetProperty("values").TryGetProperty(key, out var value)) run.Fail("fit.contour");
                var span = value.GetDouble() * 500;
                run.Metric($"{key}_view{i + 1}_mpx", (long)Math.Round(span * 1000));
                if (Math.Abs(span - width) > 4) run.Fail("fit.contour");
            }
            var target = goals.GetProperty(key).GetDouble();
            if (Math.Abs(target * 500 - width) > 4) run.Fail("fit.contour");
            var a = Size("before", key);
            var b = Size("after", key);
            initial += Math.Abs(a / h0 - target);
            final += Math.Abs(b / h1 - target);
            if (Math.Abs(b - a) >= .005) moved++;
        }
        run.Metric("initial_error_ppm", (long)Math.Round(initial * 1_000_000));
        run.Metric("final_error_ppm", (long)Math.Round(final * 1_000_000));
        run.Metric("moved_sections", moved);
        if (moved < 2 || result.GetProperty("changed").GetArrayLength() == 0 || final >= initial)
            run.Fail("fit.unchanged");
    }
}
