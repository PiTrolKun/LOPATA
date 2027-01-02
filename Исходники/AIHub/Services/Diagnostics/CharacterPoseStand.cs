using System.Text;
using System.Text.Json;
using AIHub.Services.Character3D;

namespace AIHub.Services.Diagnostics;

/// <summary>Exercise the editor's pose controls and lip material on a fixed local template.</summary>
internal static class CharacterPoseStand
{
    internal const string Code = "CHAR3D-03@1";
    internal const string Fixture = """{"kind":"pose","template":"female","joints":14,"axes":3,"bendDegrees":55,"lipTint":true}""";
    internal const string FixtureHash = "C9972BAFB011E980D96CB2A025E8C344988FE63D362A76AB634794F36A44CBB7";

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        run.Hash("pose", StandRecipe.Hash(Encoding.UTF8.GetBytes(Fixture)));
        if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
        if (!CharacterStand.HasConsent(CharacterStand.ViewportIds())) run.Unavailable("pose.license");
        run.Pass("prepare");

        run.Begin("pose");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            JsonElement result = default;
            await ShapeProbe.VerifyViewportAsync(Fixture, limit.Token, (_, data) => result = data.Clone());
            limit.Token.ThrowIfCancellationRequested();
            run.Pass("pose");
            run.Begin("validate");
            Validate(run, result);
            run.Pass("validate");
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        { run.Fail("pose.timeout"); }
        catch (TimeoutException) { run.Fail("pose.timeout"); }
        catch (Exception ex) when (ex is not StandFailure and not OperationCanceledException)
        {
            run.Metric("error_hresult", ex.HResult);
            run.Fail(run.Step == "pose" ? "pose.start" : "pose.invalid");
        }
    }

    internal static void Validate(StandRun run, JsonElement result)
    {
        double Read(string property, string metric)
        {
            var value = result.GetProperty(property).GetDouble();
            if (!double.IsFinite(value) || Math.Abs(value) > 10_000) run.Fail("pose.invalid");
            run.Metric(metric, (long)Math.Round(value * 1000));
            return value;
        }
        var joints = result.GetProperty("joints").GetInt32();
        var axes = result.GetProperty("axes").GetInt32();
        run.Metric("pose_joints", joints);
        run.Metric("pose_axes", axes);
        var angle = Read("bendDegrees", "bend_millidegrees");
        var drift = Read("feetDriftMm", "feet_drift_um");
        var drop = Read("headDropMm", "head_drop_um");
        var tint = result.GetProperty("lipTint").GetBoolean();
        run.Metric("lip_tint", tint ? 1 : 0);
        if (joints < 14 || axes != 3) run.Fail("pose.rings");
        if (angle is < 54.9 or > 55.1 || drop is < 100 or > 2000) run.Fail("pose.bend");
        if (drift is < 0 or > 1) run.Fail("pose.feet");
        if (!tint) run.Fail("pose.lips");
        if (!result.GetProperty("passed").GetBoolean()) run.Fail("pose.rings");
    }
}
