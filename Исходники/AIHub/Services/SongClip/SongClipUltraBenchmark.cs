using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;

namespace AIHub.Services.SongClip;

internal static class SongClipUltraBenchmark
{
    internal static async Task<SongClipUltraEstimate> MeasureAsync(string root, int connections, int width, int height,
        Action<double, string> report, CancellationToken token)
    {
        using var operation = ApplicationBackgroundOperations.Current?.BeginAuxiliary(ref token);
        using var storage = ManagedWorkStorage.Current.PinSettings();
        using var lease = await ModelStorageWorkGate.Current.EnterWorkAsync(token);
        using var audit = ComponentAudit.CaptureOperation();
        var key = SongClipUltraEstimate.MachineKey();
        var id = Guid.NewGuid().ToString("N");
        var directory = ManagedWorkStorage.Current.ScratchRoot("SongClip/UltraBenchmark");
        var store = new SongClipStore(directory);
        var folder = store.Folder(id);
        if (Directory.Exists(folder)) throw new IOException("SongClip.Ultra.Failed");
        Directory.CreateDirectory(folder);
        try
        {
            await SongClipUltraComponents.VerifyAsync(root, connections, token);
            await VideoRuntime.PrepareAsync(token);
            var attempt = await CreateAttemptAsync(store, id, root, connections, width, height, token);
            var clock = Stopwatch.StartNew();
            double? finishing = null;
            void Progress(double value, string message)
            {
                if (message == "SongClip.DenoFinishing") finishing ??= clock.Elapsed.TotalSeconds;
                report(value, message);
            }
            var result = await H3MontageRunner.RunAsync(attempt, store, Progress, token);
            var total = clock.Elapsed.TotalSeconds;
            if (result.UltraProfile != "SS12" || Math.Abs(result.Seconds - SongClipUltraEstimate.TestSeconds) > .1
                || finishing is not { } startFinish)
                throw new InvalidDataException("SongClip.Ultra.Failed");

            var job = store.Resolve(id, "attempts/" + attempt.Id);
            using var receipt = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job, "worker-result.json"), token));
            using var request = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job, "request.json"), token));
            var device = request.RootElement.GetProperty("device").GetString() ?? "";
            var sample = FromReceipt(receipt.RootElement, total, startFinish, width, height, key, device);
            token.ThrowIfCancellationRequested();
            sample.Save();
            return sample;
        }
        finally
        {
            // Nothing in the scratch job refers to a user song or an existing project.
            try
            {
                if (Directory.Exists(folder) && new DirectoryInfo(folder).LinkTarget is null
                    && Path.GetFullPath(folder) == Path.Combine(Path.GetFullPath(directory), id))
                    Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { OwnedProcessRegistry.Log("ultra_scratch_cleanup", "SongClip", detail: ex.Message); }
        }
    }

    internal static SongClipUltraEstimate FromReceipt(JsonElement receipt, double total, double startFinish,
        int width, int height, string key, string device)
    {
        var scene = receipt.GetProperty("ultraSceneSeconds").GetDouble();
        var setup = receipt.GetProperty("ultraSetupSeconds").GetDouble();
        var loads = receipt.GetProperty("ultraModelLoadSeconds").GetDouble();
        var assembly = receipt.GetProperty("ultraAssemblySeconds").GetDouble();
        if (receipt.GetProperty("ultraProfile").GetString() != "SS12"
            || receipt.GetProperty("ultraRevision").GetInt32() != SongClipUltra.Revision
            || receipt.GetProperty("frames").GetInt32() != SongClipUltraEstimate.TestFrames
            || setup < 0 || assembly < 0 || startFinish < setup + scene + assembly || total < startFinish)
            throw new InvalidDataException("SongClip.Ultra.Failed");
        // Host startup, audits and worker process launch are paid once. Scene includes repeated model loads.
        var result = new SongClipUltraEstimate(key, device, DateTimeOffset.UtcNow, width, height,
            startFinish - scene - assembly, scene, assembly + total - startFinish, loads);
        return result.IsSane ? result : throw new InvalidDataException("SongClip.Ultra.Failed");
    }

    internal static async Task<SongClipAttempt> CreateAttemptAsync(SongClipStore store, string id, string root,
        int connections, int width, int height, CancellationToken token)
    {
        const string song = "benchmark.wav";
        WriteBacking(store.Resolve(id, song));
        var settings = SongClipProject.DefaultDenoSettings() with
        {
            Deno = SongClipUltra.Create("SS12", width, height), Seed = 1704396213,
            Prompt = "A smooth camera move along a woodland trail in warm sunrise light."
        };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), id, song, "", "ULTRA LOPATA SS12",
            "", "", settings, root, connections)
        {
            Model = H3MusicRunner.ModelId, References = [], PlanningVersion = 1, DenoRevision = 1,
            UltraMotionRevision = SongClipUltraMotion.RevisionFor("SS12"),
            UltraImprovementRevision = SongClipUltraImprovements.RevisionFor("SS12"),
            MaintenanceComfy = VideoH3RuntimeCatalog.UsesMaintenanceComfy
        };
        var (analysis, plan) = SamplePlan(attempt);
        var binding = await SongClipScreenwriter.SourceBindingAsync(attempt, store, analysis, token);
        return attempt with { ApprovedScript = new(analysis, plan, binding, []) };
    }

    internal static (SongClipMontageAnalysis, SongClipMontagePlan) SamplePlan(SongClipAttempt attempt)
    {
        const double duration = SongClipUltraEstimate.TestSeconds;
        var analysis = new SongClipMontageAnalysis
        {
            AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision, DurationSeconds = duration,
            Slots = [new(1, 0, duration)]
        };
        var plan = new SongClipMontagePlan
        {
            InputHash = SongClipMontageProtocol.InputHash(attempt, analysis),
            GlobalStyle = "Natural light, warm amber and cool blue, realistic fine texture.",
            Shots = [new(1, 0, duration,
                "The camera tracks forward just above a wet woodland trail. A still puddle reflects tall trees as golden leaves drift across the frame.",
                [], "fresh", false, [], "wide", "eye_level")],
            Assistants = [new("lopata-ultra-benchmark", "LOPATA SS12", "1", "fixed benchmark storyboard")]
        };
        return (analysis, SongClipMontageProtocol.Validate(plan, attempt, analysis, allowEditedPrompts: true));
    }

    // Deterministic stereo PCM. No external sample, user recording or network resource.
    internal static void WriteBacking(string path)
    {
        const int rate = 32000, samples = (int)(rate * SongClipUltraEstimate.TestSeconds), bytes = samples * 4;
        using var output = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write), Encoding.ASCII);
        output.Write("RIFF"u8); output.Write(36 + bytes); output.Write("WAVEfmt "u8); output.Write(16);
        output.Write((short)1); output.Write((short)2); output.Write(rate); output.Write(rate * 4);
        output.Write((short)4); output.Write((short)16); output.Write("data"u8); output.Write(bytes);
        for (int i = 0; i < samples; i++)
        {
            var t = (double)i / rate;
            var envelope = Math.Sin(Math.PI * (t % .625) / .625);
            var sample = (short)(4500 * envelope * (Math.Sin(Math.Tau * 220 * t) + Math.Sin(Math.Tau * 330 * t)));
            output.Write(sample); output.Write(sample);
        }
    }
}
