using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services.VideoEditor;
using AIHub.Services.VideoPreparation;
using AIHub.Services.VideoUpscale;

namespace AIHub.Services.SongClip;

/// <summary>Same managed H3 lease and models, with upstream Any Song montage routing.</summary>
internal static class H3MontageRunner
{
    internal static void ValidateSettings(SongClipAttempt attempt)
    {
        SongClipUltra.Validate(attempt);
        SongClipReferences.ValidateNewAttempt(attempt);
        var s = attempt.Settings;
        var deno = SongClipModes.IsDeno(attempt);
        var m = deno ? SongClipDeno.Generation(s, attempt.DenoRevision) : s.Montage ?? new();
        var output = deno ? SongClipDeno.Output(s) : null;
        if (output is not null && (attempt.DenoRevision is not (0 or 1)
            || (attempt.DenoRevision == 1 && output.LipSync is null)
            || (attempt.DenoRevision == 0 && (output.Quality & SongClipDeno.Experimental) != 0)
            || (output.Quality & ~(SongClipDeno.Experimental | DenoQuality.Primary | DenoQuality.Kandinsky)) != 0
            || output.Quality.HasFlag(DenoQuality.Background | DenoQuality.LightDetail)))
            throw new InvalidDataException("SongClip.InvalidSettings");
        var validSize = output is not null ? SongClipDeno.Sizes.Any(size => size.Width == output.Width && size.Height == output.Height)
            : s.Width is >= 256 and <= 3840 && s.Height is >= 256 and <= 2160 && s.Width % 2 == 0 && s.Height % 2 == 0;
        if (!SongClipModes.IsMontage(attempt) || attempt.Model != H3MusicRunner.ModelId || attempt.PlanningVersion != 1
            || s.Fps != 24 || !validSize || deno && s.Deno is { SituationalTurbo: true, Turbo: false }
            || deno && s.Deno?.LipSync is { } lipSync && !Enum.IsDefined(lipSync)
            || s.Quality is < 1 or > 100 || m.Width < 256 || m.Height < 256
            || Math.Max(m.Width, m.Height) > (output?.UltraProfile is null ? 1536 : 2048)
            || m.Width % 32 != 0 || m.Height % 32 != 0 || m.Steps is < 8 or > 50 || m.ClipSeconds is < 2 or > 15
            || attempt.References is null && !string.IsNullOrWhiteSpace(attempt.Reference))
            throw new InvalidDataException("SongClip.InvalidSettings");
    }
    internal static ManagedModelArtifactCard[] BindingCards(SongClipAttempt attempt)
    {
        var cards = SongClipVariantCatalog.Cards(SongClipModes.IsDeno(attempt) ? SongClipDeno.Mode : SongClipModes.Montage,
            attempt.ModelsRoot, SongClipDeno.Accelerated(attempt), attempt.MaintenanceComfy);
        if (attempt.Settings.Deno?.UltraProfile is { } profile)
            cards = [.. cards, .. SongClipUltraComponents.Extras(attempt.ModelsRoot, profile, attempt.UltraImprovementRevision)];
        return cards;
    }

    internal static async Task<SongClipResult> RunAsync(SongClipAttempt attempt, SongClipStore store,
        Action<double, string> progress, CancellationToken token, bool measureWarmOverlap = false, string? plannerId = null,
        Action<SongClipPreviewFrame>? preview = null, bool everyStep = false)
    {
        ValidateSettings(attempt);
        using var audit = ComponentAudit.CaptureOperation();
        using var auditLog = ComponentAudit.CaptureLog(message => progress(0, message));
        await VideoRuntime.PrepareAsync(token);
        var job = store.Resolve(attempt.ProjectId, "attempts/" + Guid.ParseExact(attempt.Id, "N").ToString("N"));
        Directory.CreateDirectory(job);
        var cards = BindingCards(attempt);
        var preserveUltraPins = await H3MontageBinding.EnsureAsync(attempt, store, job, cards, token);
        var clock = Path.Combine(job, "elapsed.json");
        var prior = File.Exists(clock) ? JsonSerializer.Deserialize<double>(await File.ReadAllTextAsync(clock, token)) : 0;
        if (!double.IsFinite(prior) || prior < 0) throw new InvalidDataException("Invalid generation clock.");
        var watch = Stopwatch.StartNew(); double saved = 0;
        double Elapsed() => prior + watch.Elapsed.TotalSeconds;
        void Report(double value, string message) {
            if (watch.Elapsed.TotalSeconds - saved >= 2) { SongClipResources.SaveElapsed(clock, Elapsed()); saved = watch.Elapsed.TotalSeconds; }
            progress(value, message);
        }
        try { return await RenderAsync(attempt, store, job, Report, token, Elapsed, measureWarmOverlap, plannerId, preview, preserveUltraPins, everyStep); }
        finally { SongClipResources.SaveElapsed(clock, Elapsed()); }
    }

    private static async Task<SongClipResult> RenderAsync(SongClipAttempt attempt, SongClipStore store, string job,
        Action<double, string> progress, CancellationToken token, Func<double> elapsed, bool measureWarmOverlap, string? plannerId,
        Action<SongClipPreviewFrame>? preview, PinnedTreeFile[]? preserveUltraPins, bool everyStep)
    {
        progress(0, "SongClip.Preparing");
        // A diagnostic run owns only its worker. Leave unrelated loaded models alone.
        if (!ClipStand.IsRunning) await ApplicationBackgroundOperations.RetireModelsAsync();
        if (!File.Exists(Path.Combine(job, "worker-result.json")))
            await SongClipResources.CheckH3AudioAsync(store.Resolve(attempt.ProjectId, attempt.Song), token);
        void Log(string message) => progress(0, message);
        var accelerated = SongClipDeno.Accelerated(attempt);
        var turbo = SongClipDeno.IsTurbo(attempt);
        var situational = SongClipDeno.IsSituational(attempt);
        var codecOpsd = SongClipDenoCodecOpsd.IsSelected(attempt);
        var ultra = attempt.Settings.Deno?.UltraProfile;
        if (ultra is not null) Log(SongClipUltra.NameKey(ultra));
        else if (turbo) Log(situational ? "SongClip.DenoSituationalActive"
            : attempt.DenoRevision == 0 ? "SongClip.DenoTurboLegacyActive" : "SongClip.DenoTurboActive");
        var quality = SongClipModes.IsDeno(attempt) ? SongClipDeno.Output(attempt.Settings).Quality : DenoQuality.None;
        var kandinsky = await KandinskyVsr.ForDenoAsync(quality, attempt.ModelsRoot, Log, token);
        var deno = SongClipModes.IsDeno(attempt)
            ? await SongClipDenoComponents.PrepareAsync(attempt.ModelsRoot, attempt.Connections, token, Log, accelerated, attempt.MaintenanceComfy, ultra, attempt.UltraImprovementRevision) : null;
        var environment = deno?.Montage
            ?? await H3MontageComponents.PrepareAsync(attempt.ModelsRoot, attempt.Connections, token, Log, maintenanceComfy: attempt.MaintenanceComfy);
        await RuntimeFileAudit.VerifyAsync(deno is null ? "SongClip.H3Montage.Adapter" : "SongClip.Deno.Adapter", Path.Combine(AppContext.BaseDirectory, "Tools"),
            ApplicationBuildVersion.Value, [.. H3MontageBinding.AdapterFiles(deno is not null, accelerated, turbo, codecOpsd, situational),
                .. H3MontageBinding.QualityAdapters(quality), .. H3MontageBinding.UltraAdapters(attempt)], token);
        if (codecOpsd && !situational)
            await SongClipDenoCodecOpsd.VerifyAsync(attempt, token, Log);
        var payload = Request(attempt, store, job, environment, deno, preserveUltraPins);
        var final = Path.Combine(job, "clip.mp4");
        SongClipRecovery.Current?.Work("writer");
        var plan = await PreparePlanAsync(attempt, store, job, payload, environment.Motion.H3.Python.Python,
            progress, token, measureWarmOverlap, plannerId);
        if (plan is null || plan.Assistants is not { Length: > 0 }) throw new InvalidDataException(SongClipMontageProtocol.InvalidReply);
        var request = Path.Combine(job, "request.json");
        var direction = attempt.NewDirection && attempt.ApprovedScript is null
            ? await SongClipDirectionProduction.RenderInputAsync(attempt, store, plan, token) : null;
        var analysis = attempt.ApprovedScript?.Analysis ?? direction?.Board.Analysis;
        plan = PrepareRender(payload, attempt, plan, attempt.ApprovedScript?.ScoreBoard ?? direction?.Board, analysis,
            resumeRender: File.Exists(Path.Combine(job, "montage-state.json")));
        plan = await PrepareWorkerRequestAsync(job, payload, plan, analysis,
            deno is not null && attempt.DenoRevision == 0 && quality == DenoQuality.None, turbo, token,
            deno is null ? null : SongClipVisualProtocol.Source(attempt));
        SongClipInspectionFeed.For(attempt)?.Plan(plan);
        if (situational && codecOpsd && plan.Shots.Any(shot => shot.SceneAcceleration?.Turbo == true && shot.ReferenceIndices.Length >= 3))
            await SongClipDenoCodecOpsd.VerifyAsync(attempt, token, Log);
        var receiptPath = Path.Combine(job, "worker-result.json");
        var worker = attempt.UltraImprovementRevision == 1 ? SongClipUltraImprovements.Worker
            : ultra is not null ? SongClipUltra.Worker
            : situational ? SongClipDeno.SceneTurboWorker : codecOpsd ? SongClipDenoCodecOpsd.Worker : turbo ? SongClipDeno.TurboWorker
            : accelerated ? SongClipDeno.AcceleratedWorker : deno is not null ? SongClipDeno.Worker : null;
        try
        {
            await H3MusicRunner.RunWorkerAsync(environment.Motion.H3.Python.Python, request, job,
                (value, message) => progress(.08 + (deno is null ? .90 : .82) * value, message), token,
                montage: true, verify: File.Exists(receiptPath), worker: worker, preview: preview,
                previewSlots: everyStep ? plan.Shots.Select(x =>
                    new SongClipMontageSlot(x.Index, x.StartSeconds, x.StartSeconds + x.DurationSeconds)).ToArray() : null,
                largeGrid: H3DenoMemory.NeedsGridPolicy(worker, quality, plan.Shots),
                montageLibraries: environment.Motion.H3.Libraries);
        }
        catch (IOException error) when (turbo && error.Message == "SongClip.DenoAccelerateUnavailable")
        {
            throw new IOException("SongClip.DenoTurboUnavailable", error);
        }
        SongClipRecovery.Current?.Work("verify");
        using var receipt = JsonDocument.Parse(await File.ReadAllTextAsync(receiptPath, token));
        var ultraMotion = await H3MontageReceipt.ValidateAsync(receipt.RootElement, request, attempt, store, plan, token);
        var models = H3MusicRunner.Facts(environment.Cards).Concat(plan.Assistants)
            .Concat(attempt.ApprovedScript?.SceneModels ?? []).Concat(direction?.Models(attempt) ?? []).Distinct()
            .Append(new(H3MontageComponents.SourceId, "H3 Any Song montage", H3MontageComponents.SourceRevision, "beat analysis and montage routing"));
        if (deno is not null)
            models = models.Concat(environment.Cards.Where(card => card.ModelArtifactId is
                "video-h3-upscale-model" or "video-h3-source-upscaler" or SongClipDenoComponents.VfxId)
                .Select(card => new OutputModelUse(card.ModelArtifactId, card.DisplayName, card.Revision,
                    card.ModelArtifactId == SongClipDenoComponents.VfxId ? "RTX denoising and output finishing" : "progressive H3 latent upscaling")));
        if (accelerated)
        {
            var torch = environment.Cards.Single(card => card.ModelArtifactId == SongClipDenoComponents.SolTorchId);
            models = models.Append(new(torch.ModelArtifactId, torch.DisplayName, torch.Revision, "accelerated H3 runtime"));
        }
        if (ultra is not null)
            models = models.Concat(SongClipUltraComponents.Extras(attempt.ModelsRoot, ultra, attempt.UltraImprovementRevision).Select(card =>
                new OutputModelUse(card.ModelArtifactId, card.DisplayName, card.Revision, SongClipUltraImprovements.Role(card.ModelArtifactId, ultra))));
        if (kandinsky is not null) models = models.Append(KandinskyVsr.Model);
        var expectedModels = models.ToArray();
        if (File.Exists(final)) return await H3MusicRunner.CheckResult(final, attempt, store, expectedModels, token, ultraMotion);
        var raw = receipt.RootElement.GetProperty("output").GetString() ?? throw new InvalidDataException("Missing montage output.");
        raw = RuntimeFileAudit.Contained(job, Path.GetRelativePath(job, Path.GetFullPath(raw)));
        if (deno is not null && kandinsky is not null)
        {
            var size = SongClipDeno.Intermediate(attempt.Settings);
            var clock = H3MontageReceipt.FinishClock(receipt.RootElement);
            var runtime = new SongClipDenoRuntime(deno.Vfx, deno.Attention, deno.AcceleratedTorch, environment.Cards);
            raw = await VideoH3DenoFinish.RunAsync(environment.Motion.H3.Python, runtime, Path.Combine(job, "rtx-kandinsky"), raw,
                "setsar=1,format=yuv420p", size.Width, size.Height, 2, clock.Frames,
                attempt.Settings.Quality, true, ReportKandinskyFinish, token, kandinsky,
                duration: clock.Duration);

            void ReportKandinskyFinish(string message)
            {
                var fraction = KandinskyFrameProgress.TryRead(message, out var frames) ? .91 + .06 * frames.Fraction
                    : message == "SongClip.DenoFinishing" ? .98 : .91;
                progress(fraction, message);
            }
        }
        else if (deno is not null)
        {
            progress(.90, "SongClip.DenoFinishing");
            await H3MusicRunner.RunWorkerAsync(environment.Motion.H3.Python.Python, request, job,
                (value, message) => progress(.90 + .08 * value, message), token,
                montage: true, worker: SongClipDeno.FinishWorker, action: "--finish");
            raw = RuntimeFileAudit.Contained(job, "deno-finished.mp4");
        }
        var facts = new OutputProvenance {
            Scenario = "song-to-clip/h3_music_context", CreatedUtc = DateTimeOffset.UtcNow,
            SongClipMode = SongClipRunMode.From(attempt),
            GenerationSeconds = GenerationHistory.MeasurePublication(H3MusicRunner.Kind) ?? elapsed(),
            ModelHistory = situational
                ? $"recorded-inference; deno; situational turbo; {plan.Shots.Count(shot => shot.SceneAcceleration!.Turbo)}/{plan.Shots.Length} turbo scenes"
                : turbo ? "recorded-inference; deno; turbo" : accelerated ? "recorded-inference; deno; acceleration enabled"
                : deno is null ? "recorded-inference; montage" : "recorded-inference; deno", Models = expectedModels
        };
        if (ultra is not null)
            facts = facts with { ModelHistory = SongClipUltra.Provenance(attempt.Settings.Deno!, ultraMotion, attempt.UltraImprovementRevision) };
        else if (turbo)
            facts = facts with { ModelHistory = facts.ModelHistory + (attempt.DenoRevision == 0
                ? "; turbo schedule 8+2+2 (12 steps)" : "; turbo schedule 8+3 (11 steps, s9 omitted)") };
        facts = facts with { ModelHistory = facts.ModelHistory + SongClipDeno.QualityHistory(quality) };
        if (quality.HasFlag(DenoQuality.Primary))
            facts = facts with { ModelHistory = facts.ModelHistory + "; additional first-pass step" };
        return await FinalizeAsync(attempt, store, job, raw, final, facts, ultraMotion, progress, token);
    }

    internal static async Task<SongClipResult> FinalizeAsync(SongClipAttempt attempt, SongClipStore store,
        string job, string raw, string final, OutputProvenance facts, string[]? ultraMotion,
        Action<double, string> progress, CancellationToken token)
    {
        SongClipRecovery.Current?.Work("assembly");
        var staging = Path.Combine(job, "clip.installing.mp4"); progress(.99, "SongClip.Finalizing");
        SongClipResources.CheckMuxSpace(raw, staging);
        await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-y", "-i", raw,
            "-map", "0:v:0", "-map", "0:a:0", "-c", "copy", "-metadata", "encoded_by=LOPATA " + facts.ProgramVersion,
            "-metadata", "LOPATA_VIDEO=" + facts.Json(), "-metadata", "LOPATA_OPERATION=" + attempt.Id,
            "-metadata", "creation_time=" + facts.ExportedUtc.ToString("O"), "-movflags", "+faststart+use_metadata_tags", staging], token);
        _ = await H3MusicRunner.CheckResult(staging, attempt, store, facts.Models, token, ultraMotion);
        token.ThrowIfCancellationRequested(); File.Move(staging, final, true);
        return await H3MusicRunner.CheckResult(final, attempt, store, facts.Models, token, ultraMotion);
    }

    internal static SongClipMontagePlan PrepareRender(JsonObject payload, SongClipAttempt attempt, SongClipMontagePlan plan,
        SongClipDirectionBoard.Prepared? board, SongClipMontageAnalysis? analysis, bool resumeRender = false)
    {
        if (!resumeRender && attempt.NewDirection)
            foreach (var shot in plan.Shots)
            {
                SongClipSubjectSyntax.Check(shot.Prompt, shot.Index);
                SongClipSceneCast.Check(attempt, shot);
            }
        if (!attempt.NewDirection || board is null || !SongClipScoreMemory.Enabled(board))
            return SongClipDirectionProduction.ForRender(attempt, plan);
        // The journal belongs to the planner checkpoint. Its previous versions must
        // neither reach the renderer nor affect prompt hashes on a resumed run.
        plan = plan with { ScoreChanges = null };
        payload["scoreRender"] = SongClipScoreRender.Build(attempt, plan, board, analysis ?? board.Analysis, resumeRender);
        return plan;
    }

    internal static async Task<SongClipMontagePlan> PrepareWorkerRequestAsync(string job, JsonObject payload,
        SongClipMontagePlan plan, SongClipMontageAnalysis? analysis, bool allowPreviousDeno, bool turbo, CancellationToken token,
        SongClipLyricSource? vocalSource = null)
    {
        var path = Path.Combine(job, "request.json");
        var previous = File.Exists(path)
            ? JsonNode.Parse(await File.ReadAllTextAsync(path, token)) as JsonObject
                ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch)
            : null;
        if (payload["deno"]?["situationalTurbo"]?.GetValue<bool>() == true)
            plan = SongClipSceneTurbo.Freeze(plan, previous?["montagePlan"]?.Deserialize<SongClipMontagePlan>());
        var hasOutput = previous is not null && HasMontageOutput(job);
        var relocated = previous is not null && !hasOutput
            ? await TryRelocateVideoToolsAsync(previous, payload, token)
            : null;
        var comparable = relocated ?? previous;
        bool MatchesPrevious()
        {
            if (comparable is null) return false;
            // ULTRA already selected the exact pin from the verified input binding.
            if (payload.ContainsKey("ultraProfile")) return JsonNode.DeepEquals(comparable, payload);
            bool Matches(JsonObject candidate) => JsonNode.DeepEquals(comparable, candidate)
                || allowPreviousDeno && MatchesPreviousDeno(comparable, candidate, turbo);
            if (Matches(payload)) return true;

            const string lipSyncPin = H3MontageBinding.LipSyncAdapterPin;
            if (comparable["pins"] is not JsonObject savedPins || savedPins[lipSyncPin] is not JsonValue savedPin
                || !savedPin.TryGetValue<string>(out var savedHash) || savedHash != H3MontageBinding.PreLipSyncGridSha
                || payload["pins"] is not JsonObject pins || !pins.ContainsKey(lipSyncPin)) return false;

            // Keep the original request and receipt hashes while the audited renderer completes the missing scenes.
            var compatible = (JsonObject)payload.DeepClone();
            compatible["pins"]![lipSyncPin] = H3MontageBinding.PreLipSyncGridSha;
            return Matches(compatible);
        }

        SongClipUltraMotion.Bind(payload, plan);
        payload["montagePlan"] = JsonSerializer.SerializeToNode(plan);
        var matchesOriginal = MatchesPrevious();
        // The worker binds started scenes and receipts to the saved request.
        if (matchesOriginal && hasOutput) return plan;

        analysis ??= await ReadAnalysisAsync(Path.Combine(job, "montage-analysis.json"), token);
        var exact = ExactCut(payload, plan, analysis, vocalSource, previous);
        SongClipUltraMotion.Bind(payload, exact);
        payload["montagePlan"] = JsonSerializer.SerializeToNode(exact);

        if (comparable is not null)
        {
            var matchesExact = MatchesPrevious();
            if (matchesExact && relocated is null) return exact;
            if ((!matchesExact && !matchesOriginal) || HasMontageOutput(job))
                throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            SongClipUltraMotion.Bind(comparable, exact);
            comparable["montagePlan"] = payload["montagePlan"]!.DeepClone();
            payload = comparable;
        }
        token.ThrowIfCancellationRequested();
        SongClipStore.Atomic(path, payload);
        return exact;
    }

    internal static SongClipMontagePlan ExactCut(JsonObject payload, SongClipMontagePlan plan,
        SongClipMontageAnalysis analysis, SongClipLyricSource? vocalSource, JsonObject? previous = null)
    {
        if (plan.Shots.Length != analysis.Slots.Length) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        var shots = plan.Shots.Zip(analysis.Slots, (shot, slot) =>
        {
            if (shot.Index != slot.Index) throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
            return shot with { StartSeconds = slot.StartSeconds, DurationSeconds = slot.DurationSeconds };
        }).ToArray();
        // Jobs started before vocal direction must resume with their original prompt hashes.
        if (payload["scoreRender"] is null && vocalSource is { Timings.Length: > 0 } && payload["deno"]?["lipSync"] is not null
            && (previous is null || previous["vocalDirectionVersion"]?.GetValue<int>() == 1))
        {
            payload["vocalDirectionVersion"] = 1;
            shots = shots.Select(shot => SongClipVocalDirection.ForRender(vocalSource, shot)).ToArray();
        }
        return plan with { Shots = shots };
    }

    private static async Task<JsonObject?> TryRelocateVideoToolsAsync(JsonObject previous, JsonObject payload,
        CancellationToken token)
    {
        JsonObject? relocated = null;
        foreach (var name in new[] { "ffmpeg", "ffprobe" })
        {
            if (JsonNode.DeepEquals(previous[name], payload[name])) continue;
            if (previous[name] is not JsonValue oldValue || !oldValue.TryGetValue<string>(out var oldPath)
                || payload[name] is not JsonValue currentValue || !currentValue.TryGetValue<string>(out var currentPath)
                || string.IsNullOrEmpty(oldPath) || string.IsNullOrEmpty(currentPath))
                return null;
            try
            {
                // Both paths describe the bundled tool. Only the current, already audited copy will run.
                if (!Path.IsPathFullyQualified(oldPath) || Path.GetPathRoot(oldPath)?.Length != 3
                    || !string.Equals(Path.GetFileName(oldPath), name + ".exe", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Path.GetFileName(Path.GetDirectoryName(oldPath)), "VideoEditorRuntime", StringComparison.OrdinalIgnoreCase)
                    || await H3MontageBinding.HashAsync(oldPath, token) != await H3MontageBinding.HashAsync(currentPath, token))
                    return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return null;
            }
            relocated ??= (JsonObject)previous.DeepClone();
            relocated[name] = currentPath;
        }
        return relocated;
    }

    private static bool HasMontageOutput(string job) =>
        Directory.Exists(Path.Combine(job, "montage-clips"))
        || new[] { "montage-state.json", "worker-result.json", "montage-raw.mp4", "clip.mp4" }
            .Any(name => File.Exists(Path.Combine(job, name)));

    private static async Task<SongClipMontageAnalysis> ReadAnalysisAsync(string path, CancellationToken token)
    {
        var analysis = JsonSerializer.Deserialize<SongClipMontageAnalysis>(await File.ReadAllTextAsync(path, token))
            ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        analysis.Validate();
        return analysis;
    }

    private static bool MatchesPreviousDeno(JsonNode? previous, JsonObject payload, bool turbo)
    {
        // The extra-step implementation does not change the default schedule. Keep the saved
        // worker request and its receipts when the only differences are these two adapter revisions.
        var compatible = payload.DeepClone();
        compatible["pins"]!["lopata-deno-adapter"] = "2A5CC90FFEED708CDDD1C0EB3FBAE37040ABADD72E1B758ADFA068FBA9380175";
        if (turbo)
            compatible["pins"]!["lopata-deno-turbo-adapter"] = "3385E7C9E882959CF388D3AB0CA96B3B88441D9BB89D99A6A903D96E002504DA";
        return JsonNode.DeepEquals(previous, compatible);
    }

    internal static async Task<SongClipMontagePlan> PreparePlanAsync(SongClipAttempt attempt, SongClipStore store,
        string job, JsonObject request, string python, Action<double, string> progress, CancellationToken token,
        bool warmDuringAnalysis, string? plannerId = null)
    {
        if (attempt.ApprovedScript is { } approved)
            return await approved.ValidateAsync(attempt, store, token);
        var analysisFile = Path.Combine(job, "montage-analysis.json");
        var analyze = !File.Exists(analysisFile);
        using var early = CancellationTokenSource.CreateLinkedTokenSource(token);
        var warming = !attempt.NewDirection && warmDuringAnalysis && analyze && !File.Exists(Path.Combine(job, "montage-plan-binding.json"))
            ? WarmPlannerAsync(attempt, early.Token, plannerId) : null;
        try
        {
            if (analyze)
            {
                var analysisRequest = Path.Combine(job, "montage-analysis-request.json");
                SongClipStore.Atomic(analysisRequest, request);
                await H3MusicRunner.RunWorkerAsync(python, analysisRequest, job,
                    (value, message) => progress(.04 * value, message), token, montage: true, analyze: true);
            }
            var analysis = await ReadAnalysisAsync(analysisFile, token);
            if (attempt.NewDirection)
                return await SongClipDirectionProduction.AutomaticAsync(attempt, store, job, analysis, plannerId, progress, token);
            if (File.Exists(Path.Combine(job, "clip.mp4")))
                return await SongClipMontagePlanning.ReadCompletedAsync(attempt, store, job, analysis, token, plannerId);

            SongClipPlannerSession? warmed = null;
            if (warming is not null)
            {
                try { warmed = await warming; }
                catch (IOException failure) when (NativeHardwareFailure.IsRecoverable(failure.Message))
                { OwnedProcessRegistry.Log("montage_warm_overlap_fallback", "SongClip", detail: failure.Message); }
            }
            return await SongClipMontagePlanning.EnsureAsync(attempt, store, job, analysis,
                (value, message) => progress(.04 + .04 * value, message), token, warmed, plannerId);
        }
        finally
        {
            if (warming is not null)
            {
                await early.CancelAsync();
                try { await (await warming).DisposeAsync(); }
                catch (Exception) when (warming.IsFaulted || warming.IsCanceled) { }
            }
        }
    }

    internal static async Task<SongClipMontageAnalysis> AnalyzeForScreenwriterAsync(SongClipAttempt attempt,
        SongClipStore store, string job, Action<double, string> progress, CancellationToken token)
    {
        ValidateSettings(attempt);
        if (!SongClipModes.IsDeno(attempt)) throw new InvalidDataException("SongClip.InvalidSettings");
        Directory.CreateDirectory(job);
        var analysisFile = Path.Combine(job, "montage-analysis.json");
        if (!File.Exists(analysisFile))
        {
            using var audit = ComponentAudit.CaptureOperation();
            await VideoRuntime.PrepareAsync(token);
            await SongClipResources.CheckH3AudioAsync(store.Resolve(attempt.ProjectId, attempt.Song), token);
            var deno = await SongClipDenoComponents.PrepareAsync(attempt.ModelsRoot, attempt.Connections,
                token, message => progress(0, message), SongClipDeno.Accelerated(attempt), attempt.MaintenanceComfy, attempt.Settings.Deno?.UltraProfile, attempt.UltraImprovementRevision);
            var request = Path.Combine(job, "montage-analysis-request.json");
            SongClipStore.Atomic(request, Request(attempt, store, job, deno.Montage, deno));
            await H3MusicRunner.RunWorkerAsync(deno.Montage.Motion.H3.Python.Python, request, job,
                progress, token, montage: true, analyze: true);
        }
        var analysis = JsonSerializer.Deserialize<SongClipMontageAnalysis>(await File.ReadAllTextAsync(analysisFile, token))
            ?? throw new InvalidDataException(SongClipMontageProtocol.Mismatch);
        analysis.Validate();
        return analysis;
    }

    private static async Task<SongClipPlannerSession> WarmPlannerAsync(SongClipAttempt attempt, CancellationToken token, string? plannerId)
    {
        var session = await SongClipPlannerModel.OpenAsync(attempt, token, plannerId);
        try { await session.WarmAsync(token); return session; }
        catch { await session.DisposeAsync(); throw; }
    }

    internal static Dictionary<string, string> RequestPins(SongClipAttempt attempt, IReadOnlyList<ManagedModelArtifactCard> cards,
        bool deno, PinnedTreeFile[]? preserveUltraPins = null)
    {
        var settings = attempt.Settings;
        var quality = deno ? SongClipDeno.Output(settings).Quality : DenoQuality.None;
        var accelerated = SongClipDeno.Accelerated(attempt);
        var turbo = SongClipDeno.IsTurbo(attempt);
        var situational = SongClipDeno.IsSituational(attempt);
        var codecOpsd = SongClipDenoCodecOpsd.IsSelected(attempt);
        var pins = cards.ToDictionary(card => card.ModelArtifactId, card => card.Revision);
        if (deno)
        {
            var adapters = H3MontageBinding.IdentityAdapters(attempt);
            pins.Add("lopata-deno-adapter", adapters.Single(file => file.Path == SongClipDeno.Worker).Sha256);
            if ((quality & SongClipDeno.Experimental) != 0)
            {
                pins.Add("lopata-deno-options", (quality & SongClipDeno.Experimental).ToString());
                foreach (var adapter in H3MontageBinding.QualityAdapters(quality))
                    pins.Add("lopata-" + adapter.Path, adapter.Sha256);
            }
            if (settings.Deno?.LipSync is not null)
                pins.Add(H3MontageBinding.LipSyncAdapterPin, adapters.Single(file => file.Path == SongClipDeno.LipSyncWorker).Sha256);
            if (accelerated)
                pins.Add("lopata-deno-sol-adapter", adapters.Single(file => file.Path == SongClipDeno.AcceleratedWorker).Sha256);
            if (turbo)
                pins.Add("lopata-deno-turbo-adapter", adapters.Single(file => file.Path == SongClipDeno.TurboWorker).Sha256);
            if (situational)
                pins.Add("lopata-deno-scene-turbo-adapter", adapters.Single(file => file.Path == SongClipDeno.SceneTurboWorker).Sha256);
            if (codecOpsd || situational)
                pins.Add("lopata-codecopsd-adapter", adapters.Single(file => file.Path == SongClipDenoCodecOpsd.Worker).Sha256);
            if (codecOpsd)
                pins.Add("lopata-codecopsd-local-bundle", SongClipDenoCodecOpsd.Revision);
            if (settings.Deno?.UltraProfile is { } profile)
            {
                pins["lopata-ultra-profile"] = profile;
                var extras = H3MontageBinding.UltraAdapters(attempt);
                foreach (var adapter in preserveUltraPins is null ? extras : H3MontageBinding.WithAdapters(extras, preserveUltraPins))
                    pins["lopata-" + adapter.Path] = adapter.Sha256;
                if (attempt.UltraImprovementRevision == 1) pins[SongClipUltraImprovements.RevisionPin] = "1";
                if (attempt.UltraMotionRevision != 0)
                    pins[SongClipUltraMotion.RevisionPin] = attempt.UltraMotionRevision.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }
        return pins;
    }

    internal static void BindDirection(JsonObject request, SongClipAttempt attempt)
    {
        if (attempt.NewDirection)
        {
            request["newDirection"] = true;
            request["strictReferenceIndices"] = JsonSerializer.SerializeToNode(SongClipReferences.For(attempt)
                .Select((item, index) => (item.Direction, Number: index + 1))
                .Where(item => item.Direction is { Fidelity: "strict", Traits: null, GroupPart: null }
                    and not { Category: "appearance" or "style" or "staging" })
                .Select(item => item.Number).ToArray());
        }
    }

    internal static JsonObject Request(SongClipAttempt attempt, SongClipStore store, string job, H3MontageEnvironment environment,
        SongClipDenoEnvironment? deno, PinnedTreeFile[]? preserveUltraPins = null)
    {
        SongClipUltra.Validate(attempt);
        var h3 = environment.Motion.H3; var settings = attempt.Settings;
        var montage = deno is null ? settings.Montage ?? new() : SongClipDeno.Generation(settings, attempt.DenoRevision);
        var quality = deno is null ? DenoQuality.None : SongClipDeno.Output(settings).Quality;
        var intermediate = deno is null ? new(settings.Width, settings.Height) : quality.HasFlag(DenoQuality.Kandinsky)
            ? new(montage.Width, montage.Height) : SongClipDeno.Intermediate(settings);
        var accelerated = SongClipDeno.Accelerated(attempt);
        var situational = SongClipDeno.IsSituational(attempt);
        var codecOpsd = SongClipDenoCodecOpsd.IsSelected(attempt);
        var names = VideoH3Profile.Models(false);
        var pins = RequestPins(attempt, environment.Cards, deno is not null, preserveUltraPins);
        var request = JsonSerializer.SerializeToNode(new {
            generationMode = "montage", libraries = h3.Libraries, comfy = h3.Comfy, motionSource = environment.Motion.MotionSource,
            analysisLibraries = environment.AnalysisLibraries,
            anySongSource = environment.AnySongSource, anySongSourceRevision = H3MontageComponents.SourceRevision, job,
            song = store.Resolve(attempt.ProjectId, attempt.Song),
            reference = SongClipReferences.For(attempt).FirstOrDefault() is { } first ? store.Resolve(attempt.ProjectId, first.File) : "",
            references = H3MusicRunner.ReferencePayload(attempt, store) ?? [],
            clipSeconds = montage.ClipSeconds, width = montage.Width, height = montage.Height, steps = montage.Steps, seed = settings.Seed,
            outputWidth = intermediate.Width, outputHeight = intermediate.Height, quality = settings.Quality,
            ffmpeg = Path.Combine(VideoRuntime.DirectoryPath, "ffmpeg.exe"), ffprobe = Path.Combine(VideoRuntime.DirectoryPath, "ffprobe.exe"),
            device = h3.Python.Device, model = names["Diffusion"], encoder = names["Encoder"], videoVae = names["VideoVae"], audioVae = names["AudioVae"],
            modelFolders = VideoH3Profile.Folders(h3, false), modelId = H3MusicRunner.ModelId, sourceRevision = H3MusicComponents.SourceRevision,
            pins, memoryMode = "auto", vramReserveGb = accelerated ? 4 : 2
        })!.AsObject();
        if (H3MusicRunner.ReferenceStorage(attempt, store, job) is { } referenceStorage)
            request["referenceStorage"] = JsonSerializer.SerializeToNode(referenceStorage);
        BindDirection(request, attempt);
        if (deno is not null)
        {
            var output = SongClipDeno.Output(settings);
            if (output.UltraProfile is { } profile)
            {
                request["ultraProfile"] = profile;
                request["ultraRevision"] = output.UltraRevision;
                SongClipUltraImprovements.Bind(request, attempt, profile);
                if (profile != "SS12") request["ultraFl2va"] = SongClipUltraComponents.Fl2vaPath(attempt.ModelsRoot);
                if (profile is "RG91" or "RV91") request["ultraAdapter"] = SongClipUltraComponents.AdapterPath(attempt.ModelsRoot);
            }
            request["deno"] = JsonSerializer.SerializeToNode(new {
                width = output.Width, height = output.Height, upscaler = h3.Upscaler,
                kjNodes = h3.KjNodes, libraries = deno.Attention.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries),
                vfx = deno.Vfx
            });
            if (quality.HasFlag(DenoQuality.Primary))
                request["deno"]!["primary"] = true;
            if (quality.HasFlag(DenoQuality.Motion)) request["deno"]!["motion"] = true;
            if (quality.HasFlag(DenoQuality.Background)) request["deno"]!["background"] = true;
            if (quality.HasFlag(DenoQuality.DenseFinish)) request["deno"]!["denseFinish"] = true;
            if (quality.HasFlag(DenoQuality.LightDetail)) request["deno"]!["lightDetail"] = true;
            if (output.LipSync is { } lipSync)
                request["deno"]!["lipSync"] = SongClipDeno.LipSyncId(lipSync);
            if (situational)
                request["deno"]!["situationalTurbo"] = true;
            if (accelerated)
                request["deno"]!["torch"] = deno.AcceleratedTorch
                    ?? throw new InvalidDataException("Missing accelerated Deno runtime.");
            if (codecOpsd)
                request["deno"]!["codecOpsd"] = SongClipDenoCodecOpsd.DirectoryFor(attempt);
        }
        return request;
    }
}
