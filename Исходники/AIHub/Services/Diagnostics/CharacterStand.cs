using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Services.Character3D;

namespace AIHub.Services.Diagnostics;

/// <summary>One fixed local probe. Never accepts a user's project, picture, or .blend file.</summary>
internal static class CharacterStand
{
    internal const string Code = "CHAR3D-01@1";
    internal const string ShapeHash = "AFD83FBC1C0532B9929A90206D084C21581424C26AA119D9D05F943E92830309";
    internal const string FrameHash = "EA97A6D082AA002DA2C6324E1687D94943343C556E2D9A0AB4CC078B1C9B015C";

    internal static string[] ViewportIds() =>
        ["viewer.webview2", "nuget.Microsoft.Web.WebView2", "character3d-threejs", "character3d-templates"];
    internal static string[] LicenseIds() => [.. ViewportIds(), BlenderRuntime.Id];

    internal static bool HasConsent(string[] ids)
    {
        if (ComponentLicenseGate.ConfirmAsync is null) return true;
        var terms = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
            Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
        var receipts = terms.ReadReceipts();
        var catalog = terms.Entries;
        return ids.All(id => catalog.Any(e =>
            e.Id == id && receipts.Any(r => r.Id == id && r.Terms == e.Terms)));
    }

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(3));
        try { await CheckAsync(run, limit.Token); }
        catch (OperationCanceledException) when (limit.IsCancellationRequested && !token.IsCancellationRequested)
        { run.Fail("character.timeout"); }
        catch (TimeoutException) { run.Fail("character.timeout"); }
        catch (Exception ex) when (ex.Message is "Character3D.BlenderMissing" or "Character3D.BlenderDamaged")
        { run.Unavailable("character.component"); }
        catch (Exception ex) when (ex is not StandFailure and not OperationCanceledException)
        {
            run.Metric("error_hresult", ex.HResult);
            run.Fail(run.Step is "shape" ? "character.shape" :
                run.Step is "render" ? "character.render" : "character.invalid");
        }
    }

    private static async Task CheckAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        run.Hash("shape", StandRecipe.Hash(Encoding.UTF8.GetBytes(ShapeProbe.Fixture)));
        run.Hash("frame", StandRecipe.Hash(Encoding.UTF8.GetBytes(Character3DRenderer.CheckScene)));
        if (!StandRecipe.MatchesInputs(Code, run.Hashes)) run.Unavailable("Mismatch");
        if (!File.Exists(BlenderRuntime.Archive)) run.Unavailable("character.component");
        if (!HasConsent(LicenseIds())) run.Unavailable("character.license");
        Lopata.Updates.SafeUpdatePath.RejectLinks(run.Folder);
        if (Directory.Exists(run.Folder) || File.Exists(run.Folder)) run.Unavailable("Mismatch");
        Directory.CreateDirectory(run.Folder);
        using var storage = ManagedWorkStorage.Use(new(run.Folder, () => new() { Locations = [new() { Path = run.Folder }] }));
        using var operation = ComponentAudit.CaptureOperation();
        run.Metric("components.full_audit", ComponentAudit.Enabled ? 1 : 0);
        run.Metric("blender.cache_present", Directory.Exists(BlenderRuntime.Cache) ? 1 : 0);
        run.Pass("prepare");

        run.Begin("shape");
        await ShapeProbe.VerifyAsync(run.Folder, token, m =>
        {
            static long Microns(double metres) => (long)Math.Round(metres * 1_000_000);
            run.Metric("waist_before_um", Microns(m.WaistBefore));
            run.Metric("waist_after_um", Microns(m.WaistAfter));
            run.Metric("depth_before_um", Microns(m.DepthBefore));
            run.Metric("depth_after_um", Microns(m.DepthAfter));
            run.Metric("cloth_drop_um", Microns(m.ClothDrop));
            run.Metric("cloth_vertices", m.ClothVertices);
        });
        token.ThrowIfCancellationRequested();
        run.Metric("branch_reopen", 1);
        run.Pass("shape");

        run.Begin("render");
        await Character3DRenderer.CheckAsync(run.Folder, token);
        run.Pass("render");

        run.Begin("validate");
        var output = Path.Combine(run.Folder, "blender-check.png");
        run.Hash("png", await MusicOutputPublisher.HashAsync(output, token));
        var metadata = PngTextMetadata.Read(output);
        using var proof = JsonDocument.Parse(metadata["LOPATA_RENDER"]);
        var render = proof.RootElement;
        if (render.GetProperty("sceneSha256").GetString()?.ToUpperInvariant() != FrameHash ||
            render.GetProperty("version").GetString() != "4.5.18 LTS" ||
            render.GetProperty("width").GetInt32() != 244 || render.GetProperty("height").GetInt32() != 196 ||
            !render.GetProperty("transparent").GetBoolean() || render.GetProperty("device").GetString() != "CPU" ||
            render.GetProperty("samples").GetInt32() != 12)
            run.Fail("character.invalid");
        run.Metric("rgba_checked", 1);
        run.Metric("render_ms", (long)Math.Round(JsonSerializer.Deserialize<OutputProvenance>(metadata["LOPATA"])!
            .GenerationSeconds!.Value * 1000));
        run.Pass("validate");
    }
}
