using System.Text;
using System.Text.Json;
using AIHub.Services.Character3D;

namespace AIHub.Services.Diagnostics;

/// <summary>Exercise two hand contacts, pose protection and choosing a result on a built-in figure.</summary>
internal static class CharacterContactsStand
{
    internal const string Code = "CHAR3D-05@1";
    internal const string Fixture =
        """{"kind":"contacts","template":"female","bendDegrees":90,"targets":["knee","backThigh"],"selection":true}""";
    internal const string FixtureHash = "A0E25A7FF8A68940363E2EF022A72F9B49144A48AACE5B9A04E5DB1FADE5BDA2";

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        run.Hash("contacts", StandRecipe.Hash(Encoding.UTF8.GetBytes(Fixture)));
        if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
        if (!CharacterStand.HasConsent(CharacterStand.ViewportIds())) run.Unavailable("contacts.license");
        run.Pass("prepare");

        run.Begin("contacts");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            JsonElement result = default;
            await ShapeProbe.VerifyViewportAsync(Fixture, limit.Token, (_, data) => result = data.Clone());
            limit.Token.ThrowIfCancellationRequested();
            run.Pass("contacts");
            run.Begin("validate");
            Validate(run, result);
            run.Pass("validate");
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        { run.Fail("contacts.timeout"); }
        catch (TimeoutException) { run.Fail("contacts.timeout"); }
        catch (Exception ex) when (ex is not StandFailure and not OperationCanceledException)
        {
            run.Metric("error_hresult", ex.HResult);
            run.Fail(run.Step == "contacts" ? "contacts.start" : "contacts.invalid");
        }
    }

    internal static void Validate(StandRun run, JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object) run.Fail("contacts.invalid");
        double Measure(string name, string metric)
        {
            if (!result.TryGetProperty(name, out var item) || item.ValueKind != JsonValueKind.Number ||
                !item.TryGetDouble(out var value) || !double.IsFinite(value) || value is < 0 or > 1_000_000)
                throw new StandFailure("contacts.invalid");
            run.Metric(metric, (long)Math.Round(value * 1000));
            return value;
        }
        bool Flag(string name)
        {
            if (!result.TryGetProperty(name, out var field) || field.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                run.Fail("contacts.invalid");
            return field.GetBoolean();
        }

        var bend = Measure("bendDegrees", "contacts_bend_mdeg");
        var knee = Measure("kneeGapMm", "contacts_knee_um");
        var thigh = Measure("backThighGapMm", "contacts_back_thigh_um");
        var feet = Measure("feetDriftMm", "contacts_feet_drift_um");
        var locked = Flag("protected");
        var released = Flag("released");
        run.Metric("contacts_protected", locked ? 1 : 0);
        run.Metric("contacts_released", released ? 1 : 0);
        if (bend is < 89 or > 91) run.Fail("contacts.bend");
        if (knee > 20) run.Fail("contacts.knee");
        if (thigh > 20) run.Fail("contacts.thigh");
        if (feet > 1) run.Fail("contacts.feet");
        if (!locked) run.Fail("contacts.protection");
        if (!released) run.Fail("contacts.release");
        if (!Flag("passed")) run.Fail("contacts.invalid");
        var selection = Flag("selection");
        run.Metric("contacts_selection", selection ? 1 : 0);
        if (!selection) run.Fail("contacts.selection");
    }
}
