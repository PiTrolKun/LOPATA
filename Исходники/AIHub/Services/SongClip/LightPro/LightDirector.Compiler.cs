using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

internal sealed partial class LightDirector
{
    internal static async Task VerifyAsync(SongClipAttempt attempt, SongClipStore store, LightProduction state,
        CancellationToken token)
    {
        if (!attempt.LightPro || state.Script is not { ScoreBoard: not null } script
            || state.Scenes.Length != script.Plan.Shots.Length || state.Issues.Any(x => !x.Accepted))
            throw Mismatch();
        await script.ValidateAsync(attempt, store, token);
        var commands = await CompileAsync(attempt, store, script, token);
        for (var i = 0; i < state.Scenes.Length; i++)
        {
            var scene = state.Scenes[i];
            var slot = script.Analysis.Slots[i];
            if (scene.Index != slot.Index || scene.Start != slot.StartSeconds || scene.End != slot.EndSeconds
                || scene.Prompt != commands[i]) throw Mismatch();
        }
    }

    // Same pinned adapter and compositor as the actual run. This process only needs Python
    // and a verified source tree. No torch import, model preparation or H3 working directory.
    internal static async Task<string[]> CompileAsync(SongClipAttempt attempt, SongClipStore store,
        SongClipApprovedScript script, CancellationToken token)
    {
        const string worker = "song_clip_lightpro.py";
        using var audit = ComponentAudit.CaptureOperation();
        await RuntimeFileAudit.VerifyAsync("SongClip.LightPro.Compiler", Path.Combine(AppContext.BaseDirectory, "Tools"),
            ApplicationBuildVersion.Value, H3MontageBinding.Pin([.. H3MontageBinding.Scripts,
                (worker, "AIHub.SongClip.LightProCompiler")]), token);
        var source = H3MontageComponents.Cards(attempt.ModelsRoot, attempt.MaintenanceComfy)
            .Single(card => card.ModelArtifactId == H3MontageComponents.SourceId);
        var runtime = await H3MontageComponents.PrepareSourceAsync(source, token, _ => { });
        var python = await ManagedPythonRuntime.ResolveAsync(ManagedPythonRuntime.HasCpu ? "cpu" : "auto", token,
            probeCpuWithTorch: false);
        var payload = new JsonObject
        {
            ["anySongSource"] = runtime,
            ["duration"] = script.Analysis.DurationSeconds,
            ["pictures"] = JsonSerializer.SerializeToNode(H3MusicRunner.ReferencePayload(attempt, store) ?? [])
        };
        H3MontageRunner.BindDirection(payload, attempt);
        var plan = H3MontageRunner.PrepareRender(payload, attempt, script.Plan, script.ScoreBoard, script.Analysis);
        var exact = H3MontageRunner.ExactCut(payload, plan, script.Analysis, SongClipVisualProtocol.Source(attempt));
        payload["montagePlan"] = JsonSerializer.SerializeToNode(exact);
        var job = Directory.CreateTempSubdirectory("Lopata-LightPro-").FullName;
        var request = Path.Combine(job, "compile.json");
        var output = Path.Combine(job, "commands.json");
        try
        {
            SongClipStore.Atomic(request, payload);
            await H3MusicRunner.RunWorkerAsync(python.Python, request, job, (_, _) => { }, token,
                montage: true, worker: worker, action: "--compile");
            var commands = JsonSerializer.Deserialize<string[]>(await File.ReadAllTextAsync(output, token));
            if (commands is null || commands.Length != exact.Shots.Length || commands.Any(string.IsNullOrWhiteSpace))
                throw Mismatch();
            return commands;
        }
        finally
        {
            try
            {
                File.Delete(request);
                File.Delete(output);
                File.Delete(Path.Combine(job, "progress.jsonl"));
                File.Delete(Path.Combine(job, "stderr.log"));
                Directory.Delete(job);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
