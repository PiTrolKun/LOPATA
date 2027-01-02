using System.Text;
using System.Text.Json;
using AIHub.Services.Character3D;

namespace AIHub.Services.Diagnostics;

/// <summary>Exercise the working form controls on a built-in figure.</summary>
internal static class CharacterFormStand
{
    internal const string Code = "CHAR3D-07@1";
    internal const string Fixture =
        """{"kind":"form","edge":2,"hand":1.25,"minimum":120}""";
    internal const string FixtureHash = "EB64D31A692421F4C340DA8591B18E633EF2BA662064BBF5BA05CB90F71BF11C";

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        run.Hash("form", StandRecipe.Hash(Encoding.UTF8.GetBytes(Fixture)));
        if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
        if (!CharacterStand.HasConsent(CharacterStand.ViewportIds())) run.Unavailable("form.license");
        run.Pass("prepare");

        run.Begin("form");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            JsonElement result = default;
            await ShapeProbe.VerifyViewportAsync(Fixture, limit.Token, (_, data) => result = data.Clone());
            limit.Token.ThrowIfCancellationRequested();
            run.Pass("form");
            run.Begin("validate");
            var count = result.GetProperty("total").GetInt32();
            var growth = result.GetProperty("increase").GetDouble();
            run.Metric("form_controls", count);
            run.Metric("form_growth_mm", (long)Math.Round(growth * 1000));
            foreach (var key in new[] { "extend", "restore", "sides", "softness", "clothing", "passed" })
            {
                var passed = result.GetProperty(key).GetBoolean();
                run.Metric("form_" + key, passed ? 1 : 0);
                if (!passed) run.Fail("form." + key);
            }
            if (count < 120 || !double.IsFinite(growth) || growth <= .001) run.Fail("form.invalid");
            run.Pass("validate");
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        { run.Fail("form.timeout"); }
        catch (TimeoutException) { run.Fail("form.timeout"); }
        catch (Exception ex) when (ex is not StandFailure and not OperationCanceledException)
        {
            run.Metric("error_hresult", ex.HResult);
            run.Fail(run.Step == "form" ? "form.start" : "form.invalid");
        }
    }
}
