using System.Diagnostics;
using System.IO;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services.Diagnostics;
using AIHub.Services.VideoEditor;

namespace AIHub.Services.SongClip;

/// <summary>One isolated RV91 scene and a read-only replay of its committed checkpoint.</summary>
internal static class ClipStand
{
    private static readonly AsyncLocal<bool> LocalRun = new();
    internal static bool IsRunning => LocalRun.Value;
    internal const long RequiredSpace = 4L * 1024 * 1024 * 1024;
    internal const int TimeoutMinutes = 180;

    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IsRunning) run.Unavailable("ClipInputs");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromMinutes(TimeoutMinutes));
        LocalRun.Value = true;
        try { await ExecuteAsync(run, limit.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && limit.IsCancellationRequested)
        { run.Fail("ClipTimeout"); }
        catch (OperationCanceledException) { throw; }
        catch (StandFailure) { throw; }
        catch (Exception ex) when (ex.Message is "SongClip.DownloadRequired" or "VideoPrep.H3FilesRequired"
            or "SongClip.DenoAccelerateUnavailable" or "SongClip.DenoTurboUnavailable" or "VideoEditor.RuntimeMissing")
        { run.Unavailable("ClipComponents"); }
        catch (Exception ex) when (ex.Message is "SongClip.DenoGpuRequired" or "SongClip.GpuProbeFailed")
        { run.Unavailable("ClipGpu"); }
        catch (Exception ex) when (ex.Message == "SongClip.MuxDiskSpace" || (ex.HResult & 0xffff) == 112)
        { run.Unavailable("ClipSpace"); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or JsonException or UnauthorizedAccessException or KeyNotFoundException)
        {
            run.Fail(run.Step switch
            {
                "prepare" => "ClipInputs", "validate" => "ClipOutput", "resume" => "ClipResume", _ => "ClipRender"
            });
        }
        finally { LocalRun.Value = false; }
    }

    private static async Task ExecuteAsync(StandRun run, CancellationToken token)
    {
        run.Begin("prepare");
        var folder = Path.Combine(run.Folder, "CLIP-01");
        Lopata.Updates.SafeUpdatePath.RejectLinks(folder);
        if (Directory.Exists(folder) || File.Exists(folder)) run.Unavailable("ClipInputs");
        if (!Path.IsPathFullyQualified(run.ModelsRoot)) run.Unavailable("ClipComponents");
        if (!VideoPreparation.VideoH3RuntimeCatalog.UsesMaintenanceComfy) run.Unavailable("ClipEngineSet");
        run.Metric("components.engine_set", 3);
        if (new DriveInfo(Path.GetPathRoot(folder)!).AvailableFreeSpace < RequiredSpace) run.Unavailable("ClipSpace");
        Directory.CreateDirectory(folder);
        using var storage = ManagedWorkStorage.Use(new(folder, () => new() { Locations = [new() { Path = folder }] }));
        run.Metric("components.full_audit", ComponentAudit.Enabled ? 1 : 0);
        using var operation = ComponentAudit.CaptureOperation();
        using var lease = await ModelStorageWorkGate.Current.EnterWorkAsync(token);
        using var library = ManagedModelLibraryStore.UseDiagnosticLibrary(Path.Combine(folder, "library"));
        var store = new SongClipStore(folder);
        var attempt = await ClipStandFixture.CreateAsync(store, run.ModelsRoot, run.Connections, token);
        var source = store.Resolve(attempt.ProjectId, attempt.Song);
        var picture = store.Resolve(attempt.ProjectId, attempt.Reference);
        var audioHash = await H3MontageBinding.HashAsync(source, token);
        var imageHash = await H3MontageBinding.HashAsync(picture, token);
        var planHash = SongClipMontageProtocol.Hash(attempt.ApprovedScript!.Plan);
        run.Hash("audio", audioHash);
        run.Hash("reference", imageHash);
        run.Hash("plan", planHash);
        run.Hash("manifest", Manifest(attempt, audioHash, imageHash, planHash));
        if (!StandRecipe.MatchesInputs("CLIP-01@1", run.Hashes)) run.Unavailable("Mismatch");
        run.Metric("seed", ClipStandFixture.Seed);
        run.Metric("audio_samples", 140000);
        run.Metric("sample_rate", 32000);
        run.Metric("reference_count", 1);
        run.Metric("reference_width", 512);
        run.Metric("reference_height", 512);
        await CheckComponentsAsync(run, attempt, token);
        var job = store.Resolve(attempt.ProjectId, "attempts/" + attempt.Id);
        if (Directory.Exists(job)) run.Unavailable("ClipInputs");
        run.Pass("prepare");

        run.Begin("render");
        var evidence = new ClipStandEvidence(run);
        var result = await RenderAsync(run, evidence, attempt, store, job, false, token);
        evidence.ValidateRender();
        run.Pass("render");

        run.Begin("validate");
        var file = store.Resolve(attempt.ProjectId, result.File);
        var shot = RuntimeFileAudit.Contained(job, "montage-clips/000001.mp4");
        var receipt = RuntimeFileAudit.Contained(job, "worker-result.json");
        var outputHash = await H3MontageBinding.HashAsync(file, token);
        var shotHash = await H3MontageBinding.HashAsync(shot, token);
        var receiptHash = await H3MontageBinding.HashAsync(receipt, token);
        run.Hash("output", outputHash);
        run.Hash("scene", shotHash);
        run.Metric("output_bytes", new FileInfo(file).Length);
        await ValidateAsync(run, result, job, receipt, file, token);
        var lastWrite = File.GetLastWriteTimeUtc(shot);
        run.Pass("validate");

        run.Begin("resume");
        var replay = new ClipStandEvidence(run);
        var reopened = await RenderAsync(run, replay, attempt, new SongClipStore(folder), job, true, token);
        replay.ValidateResume();
        if (reopened.File != result.File || reopened.Id != result.Id || File.GetLastWriteTimeUtc(shot) != lastWrite
            || await H3MontageBinding.HashAsync(file, token) != outputHash
            || await H3MontageBinding.HashAsync(shot, token) != shotHash
            || await H3MontageBinding.HashAsync(receipt, token) != receiptHash
            || await H3MontageBinding.HashAsync(source, token) != audioHash
            || await H3MontageBinding.HashAsync(picture, token) != imageHash)
            run.Fail("ClipResume");
        run.Metric("resume.unchanged", 1);
        run.Pass("resume");
    }

    internal static string Manifest(SongClipAttempt attempt, string audio, string reference, string plan) =>
        SongClipMontageProtocol.Hash(new
        {
            code = "CLIP-01", revision = 1, audio, reference, plan, attempt.Settings,
            attempt.PlanningVersion, attempt.DenoRevision, attempt.UltraImprovementRevision, attempt.UltraMotionRevision,
            attempt.NewDirection, previewEveryStep = true, clean = true, warmup = false, retryPerStage = 1,
            timeoutMinutes = TimeoutMinutes, frames = ClipStandFixture.Frames, rawFrames = ClipStandFixture.RawFrames,
            durationToleranceMs = 100, resume = "verify-unmodified"
        });

    private static ComponentStatusSnapshot[] AvailableCuda() => new ComponentManager().GetStatus()
        .Where(s => s.IsAvailable && s.Entry.Id is HardwareRuntimeCatalog.PythonCudaId or HardwareRuntimeCatalog.PythonCuda128Id)
        .ToArray();

    internal static string[] LicenseIds(ManagedModelArtifactCard[] cards, ComponentStatusSnapshot[] cuda) =>
        cards.Select(c => c.ModelArtifactId).Append("video.ffmpeg").Concat(cuda.SelectMany(s => s.Entry.LicenseIds))
            .Distinct(StringComparer.Ordinal).ToArray();

    internal static string[] LicenseIds(string root, int connections)
    {
        if (!Path.IsPathFullyQualified(root) || !VideoPreparation.VideoH3RuntimeCatalog.UsesMaintenanceComfy)
            throw new InvalidOperationException();
        var attempt = ClipStandFixture.CreateAttempt(Guid.NewGuid().ToString("N"), root, connections);
        return LicenseIds(H3MontageRunner.BindingCards(attempt), AvailableCuda());
    }

    private static async Task CheckComponentsAsync(StandRun run, SongClipAttempt attempt, CancellationToken token)
    {
        var cards = H3MontageRunner.BindingCards(attempt);
        var addresses = ModelStorageAddresses.Current.Read();
        foreach (var card in cards) ModelStorageAddresses.Apply(card, addresses);
        run.Hash("components", SongClipMontageProtocol.Hash(cards.OrderBy(c => c.ModelArtifactId, StringComparer.Ordinal)
            .Select(c => new { c.ModelArtifactId, c.Revision, files = c.Files.Select(f => new { f.RelativePath, f.SizeBytes, f.Sha256 }) })));
        if (run.Hashes["components"] != "0B8B2100785C6FEFB5F4D27D010912E67964B4F6E5484267232D2F3D92317D4A")
            run.Unavailable("ClipComponents");
        var files = SongClipVariantCatalog.Files(cards);
        run.Metric("components.files", files.Length);
        run.Metric("components.bytes", files.Sum(f => f.File.SizeBytes));
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            var info = new FileInfo(file.Path);
            if (!info.Exists || info.Length != file.File.SizeBytes)
            {
                run.Metric(info.Exists ? "components.wrongSize" : "components.missing", 1);
                run.Unavailable("ClipComponents");
            }
        }
        var cuda = AvailableCuda();
        if (cuda.Length == 0) run.Unavailable("ClipGpu");
        if (ComponentLicenseGate.ConfirmAsync is not null)
        {
            var licenses = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
                Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
            var catalog = licenses.Entries;
            var receipts = licenses.ReadReceipts();
            var ids = LicenseIds(cards, cuda);
            foreach (var id in ComponentLicenseService.ExpandSelection(ids, catalog))
                if (!catalog.Any(e => e.Id == id && receipts.Any(r => r.Id == id && r.Terms == e.Terms)))
                    run.Unavailable("ClipLicense");
        }
        var tools = Path.Combine(AppContext.BaseDirectory, "Tools");
        foreach (var name in new[] { H3DenoMemory.Launcher, H3DenoMemory.UltraModule, H3DenoMemory.Projection,
            H3DenoMemory.Sparse, SongClipUltraImprovements.Worker, "song_clip_ultra3_forecast.py", "song_clip_deno_preview.py" })
        {
            var path = RuntimeFileAudit.Contained(tools, name);
            if (!File.Exists(path)) run.Unavailable("ClipComponents");
            run.Hash(name, await H3MontageBinding.HashAsync(path, token));
        }
        await VideoRuntime.PrepareAsync(token);
        await SongClipLivePreview.VerifyAsync(tools, "song_clip_deno_preview.py", token);
    }

    private static async Task<SongClipResult> RenderAsync(StandRun run, ClipStandEvidence evidence, SongClipAttempt attempt,
        SongClipStore store, string job, bool replay, CancellationToken token)
    {
        var controller = new BackgroundOperationController(new BackgroundOperationStore(
            Path.Combine(store.Root, replay ? "resume" : "render", "state.json"), archiveResults: false));
        var state = new BackgroundOperationState
        {
            Kind = H3MusicRunner.Kind, Title = "CLIP-01", Private = true, Project = attempt.ProjectId,
            Input = JsonSerializer.SerializeToElement(new { attempt.Id, replay })
        };
        var log = Path.Combine(job, "progress.jsonl");
        var startAttempt = run.Attempt;
        int calls = 0;
        try
        {
            return await controller.RunAsync(state, async current =>
            {
                run.SetAttempt(startAttempt + calls++);
                evidence.BeginAttempt();
                run.Metric("recovery.active", SongClipRecovery.Current is null ? 0 : 1);
                run.Metric("recovery.memory", SongClipRecovery.Current?.RetryWithSmallerRows == true ? 1 : 0);
                var previous = File.Exists(log) ? new FileInfo(log).Length : 0;
                var watch = Stopwatch.StartNew();
                double peak = 0;
                int nextPercent = 5;
                var verified = false;
                run.Metric("components.check_started", 1);
                try
                {
                    return await H3MontageRunner.RunAsync(attempt, store, (value, _) =>
                    {
                        if (!verified && value > 0)
                        {
                            verified = true;
                            run.Metric("components.to_first_progress_ms", watch.ElapsedMilliseconds);
                        }
                        if (value > peak)
                        {
                            run.Progress(peak = Math.Min(.99, value));
                            var percent = (int)(peak * 100);
                            if (percent >= nextPercent)
                            {
                                run.Metric("progress.percent", percent);
                                nextPercent = 5 * (1 + percent / 5);
                            }
                        }
                    }, current, preview: evidence.Preview, everyStep: true);
                }
                finally
                {
                    run.Metric("elapsed_ms", watch.ElapsedMilliseconds);
                    await evidence.ReadAsync(log, previous);
                }
            }, () => Task.CompletedTask, token, notifyOnCompletion: false);
        }
        catch (Exception error) when (!token.IsCancellationRequested
            && (evidence.OutOfMemory || error.Message == "SongClip.CudaOutOfMemoryError"))
        {
            run.Fail("ClipMemory");
            throw;
        }
    }

    private static async Task ValidateAsync(StandRun run, SongClipResult result, string job, string receipt,
        string file, CancellationToken token)
    {
        using var data = JsonDocument.Parse(await File.ReadAllTextAsync(receipt, token));
        var root = data.RootElement;
        var identity = root.GetProperty("shotReceipts")[0].GetProperty("identity");
        var frames = identity.GetProperty("outputFrames").GetInt32();
        var raw = identity.GetProperty("rawFrames").GetInt32();
        run.Metric("frames", frames);
        run.Metric("raw_frames", raw);
        run.Hash("prompt", root.GetProperty("referencePromptSha256")[0].GetString() ?? "");
        using var request = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job, "request.json"), token));
        var deno = request.RootElement.GetProperty("deno");
        if (frames != ClipStandFixture.Frames || raw != ClipStandFixture.RawFrames
            || root.GetProperty("seed").GetInt64() != ClipStandFixture.Seed
            || root.GetProperty("referenceInputs").GetArrayLength() != 1
            || deno.GetProperty("lipSync").GetString() != "enhanced"
            || result.UltraProfile != "RV91" || result.OutputResolution != 2160)
            run.Fail("ClipRoute");
        var text = await VideoRuntime.RunAsync(true, ["-v", "error", "-count_frames", "-show_entries",
            "stream=codec_type,width,height,nb_read_frames,avg_frame_rate", "-of", "json", file], token);
        using var media = JsonDocument.Parse(text);
        var streams = media.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.Single(s => s.GetProperty("codec_type").GetString() == "video");
        run.Metric("width", video.GetProperty("width").GetInt32());
        run.Metric("height", video.GetProperty("height").GetInt32());
        run.Metric("duration_ms", (long)Math.Round(result.Seconds * 1000));
        if (streams.Count(s => s.GetProperty("codec_type").GetString() == "audio") != 1
            || video.GetProperty("width").GetInt32() != 3840 || video.GetProperty("height").GetInt32() != 2160
            || video.GetProperty("avg_frame_rate").GetString() != "24/1"
            || !int.TryParse(video.GetProperty("nb_read_frames").GetString(), out var decoded) || decoded != frames
            || Math.Abs(result.Seconds - ClipStandFixture.Seconds) > .1)
            run.Fail("ClipOutput");
        run.Metric("fps", ClipStandFixture.Rate);
    }
}
