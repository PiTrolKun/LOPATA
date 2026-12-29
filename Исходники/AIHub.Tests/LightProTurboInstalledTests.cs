using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Tests;

/// <summary>Opt-in comparison of one self-contained lightPRO shot using the installed Deno Turbo worker.
/// AIHUB_LIGHTPRO_TURBO points at a private fixture JSON (Project, Shot, Recast, optional Picture and Replacement,
/// or a detached Rehearsal produced from the same project by LightProInstalledTests).
/// Only AIHUB_LIGHTPRO_TURBO_RENDER=1 runs inference. Each pass gets an isolated directory next to the fixture.</summary>
[TestClass, DoNotParallelize]
public sealed class LightProTurboInstalledTests
{
    private sealed record Fixture(string Project, int Shot, bool Recast = false, int Picture = 0, string? Replacement = null,
        string? Rehearsal = null);

    public TestContext TestContext { get; set; } = null!;

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task IsolatedTurboShotPreservesTheFullLightProCommand()
    {
        if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_TURBO") is not { Length: > 0 } file)
        {
            Assert.Inconclusive("Set AIHUB_LIGHTPRO_TURBO to a private fixture outside the original project.");
            return;
        }
        var token = TestContext.CancellationToken;
        Assert.IsTrue(Path.IsPathFullyQualified(file));
        var fixture = JsonSerializer.Deserialize<Fixture>(await File.ReadAllTextAsync(file, token))!;
        Assert.IsTrue(Path.IsPathFullyQualified(fixture.Project));
        var source = new FileInfo(fixture.Project);
        Assert.AreEqual("project.json", source.Name);
        var directory = Path.GetDirectoryName(Path.GetFullPath(file))!;
        Assert.IsFalse((directory + Path.DirectorySeparatorChar).StartsWith(
            source.Directory!.FullName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        var originalHash = await H3MontageBinding.HashAsync(source.FullName, token);
        var store = new SongClipStore(source.Directory.Parent!.FullName);
        var project = store.Load(source.Directory.Name);
        Assert.IsNotNull(project.LightPro?.InputSnapshot);
        Assert.AreEqual(project.Id, project.LightPro.InputSnapshot.ProjectId);
        var root = Directory.CreateDirectory(Path.Combine(directory, $"shot-{fixture.Shot:D2}-{Guid.NewGuid():N}")).FullName;
        Console.WriteLine(root);
        using var audit = ComponentAudit.UseTestStore(ComponentAudit.StoreDirectory, enabled: false);
        using var operation = ComponentAudit.CaptureOperation();
        var gate = ComponentLicenseGate.ConfirmAsync;
        var engine = EngineSetSelection.ActiveId;
        ComponentLicenseGate.ConfirmAsync = ExistingConsentOnly;
        try
        {
            var selection = Path.Combine(AppDataPaths.BaseDirectory, "engine-sets.json");
            if (File.Exists(selection))
            {
                var engines = JsonSerializer.Deserialize<EngineSetState>(File.ReadAllText(selection), EngineSetCatalog.JsonOptions)!;
                EngineSetSelection.Publish(engines.ActiveId, EngineSetSelection.RecommendedId);
            }
            await ProbeAsync(root, fixture, project.LightPro, store, token);
        }
        finally
        {
            EngineSetSelection.Publish(engine, EngineSetSelection.RecommendedId);
            ComponentLicenseGate.ConfirmAsync = gate;
        }
        Assert.AreEqual(originalHash, await H3MontageBinding.HashAsync(source.FullName, token));
    }

    private static async Task ProbeAsync(string root, Fixture fixture, LightProDraft draft,
        SongClipStore original, CancellationToken token)
    {
        var source = draft.InputSnapshot!;
        var state = draft.Production;
        if (fixture.Rehearsal is { Length: > 0 } rehearsal)
        {
            Assert.IsTrue(Path.IsPathFullyQualified(rehearsal));
            state = JsonSerializer.Deserialize<LightProduction>(await File.ReadAllTextAsync(rehearsal, token))!;
            Assert.IsNotNull(state.Script);
        }
        var script = state.Script!;
        Assert.AreEqual("RV91", source.Settings.Deno?.UltraProfile);
        Assert.IsTrue(source.LightPro && source.NewDirection && source.Settings.Seed >= 0);
        await script.ValidateAsync(source, original, token);
        var offset = fixture.Shot - 1;
        var previous = state.Scenes[offset];
        Assert.AreEqual(fixture.Shot, previous.Index);
        if (fixture.Recast)
        {
            var language = new LocalizationService();
            language.Load("ru");
            var director = new LightDirector(source, original, script.Analysis, draft,
                (_, _, _, _, _, _) => throw new InvalidOperationException("The replay cannot call a planner."),
                () => throw new InvalidOperationException("The replay cannot save a draft."), (_, _) => { }, language.T);
            director.Recast(state);
            var recast = director.Plan(state, SongClipVisualProtocol.Source(source));
            script = script with { Plan = recast, ScoreBoard = state.Board };
            await script.ValidateAsync(source, original, token);
        }
        var commands = await LightDirector.CompileAsync(source, original, script, token);
        var command = commands[offset];
        if (!fixture.Recast) Assert.AreEqual(previous.Prompt, command);
        var shot = script.Plan.Shots[offset];
        Assert.AreEqual("fresh", shot.Transition, "An anchored shot cannot be sampled in isolation.");
        Assert.AreEqual(previous.Start, shot.StartSeconds);
        Assert.AreEqual(previous.End, shot.StartSeconds + shot.DurationSeconds, 1e-6);
        SongClipStore.Atomic(Path.Combine(root, "full.json"), new { script.Plan, Commands = commands });
        await File.WriteAllTextAsync(Path.Combine(root, "command.txt"), command, token);

        var store = new SongClipStore(Path.Combine(root, "projects"));
        var id = Guid.NewGuid().ToString("N");
        var pictures = SongClipReferences.For(source).ToArray();
        Assert.IsTrue(fixture.Replacement is null ? fixture.Picture == 0 :
            shot.ReferenceIndices.Contains(fixture.Picture) && Path.IsPathFullyQualified(fixture.Replacement));
        for (var i = 0; i < pictures.Length; i++)
        {
            var file = fixture.Picture == i + 1 ? fixture.Replacement! : original.Resolve(source.ProjectId, pictures[i].File);
            pictures[i] = pictures[i] with { File = await store.ImportAsync(id, file, token) };
        }
        await VideoRuntime.PrepareAsync(token);
        // Cut after decoding at 48 kHz, exactly 2000 samples per 24 fps frame.
        var fragment = Path.Combine(root, "segment.wav");
        var begin = (long)Math.Round(shot.StartSeconds * 48000);
        var end = (long)Math.Round((shot.StartSeconds + shot.DurationSeconds) * 48000);
        await VideoRuntime.RunAsync(false, ["-nostdin", "-v", "error", "-i", original.Resolve(source.ProjectId, source.Song),
            "-map", "0:a:0", "-af", $"aresample=48000,atrim=start_sample={begin}:end_sample={end},asetpts=PTS-STARTPTS",
            "-ac", "2", "-c:a", "pcm_f32le", "-map_metadata", "-1", fragment], token);
        var portrait = source.Settings.Deno!.Width < source.Settings.Deno.Height;
        var turbo = new SongClipDenoSettings(portrait ? 1080 : 1920, portrait ? 1920 : 1080)
            { Accelerate = true, Turbo = true, LipSync = source.Settings.Deno.LipSync };
        var attempt = SongClipDeno.ForNewAttempt(source with
        {
            ProjectId = id, Id = Guid.NewGuid().ToString("N"), Song = await store.ImportAsync(id, fragment, token),
            References = pictures, Reference = pictures.FirstOrDefault()?.File ?? "", ApprovedScript = null,
            Settings = source.Settings with { Deno = turbo, Seed = (source.Settings.Seed + offset) % (1L << 53) }
        });
        H3MontageRunner.ValidateSettings(attempt);
        Assert.IsTrue(SongClipDeno.IsTurbo(attempt) && attempt.UltraImprovementRevision == 0);
        await RunAsync(root, attempt, store, script, shot, command, token);
    }

    private static async Task RunAsync(string root, SongClipAttempt attempt, SongClipStore store,
        SongClipApprovedScript script, SongClipMontageShot shot, string command, CancellationToken token)
    {
        var job = Directory.CreateDirectory(store.Resolve(attempt.ProjectId, "attempts/" + attempt.Id)).FullName;
        var gate = new object();
        void Log(string message)
        {
            lock (gate) File.AppendAllText(Path.Combine(root, "probe.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
        }
        var deno = await SongClipDenoComponents.PrepareAsync(attempt.ModelsRoot, attempt.Connections, token, Log,
            accelerated: true, maintenanceComfy: attempt.MaintenanceComfy);
        var codec = SongClipDenoCodecOpsd.IsSelected(attempt);
        var worker = codec ? SongClipDenoCodecOpsd.Worker : SongClipDeno.TurboWorker;
        await RuntimeFileAudit.VerifyAsync("SongClip.Deno.Adapter", Path.Combine(AppContext.BaseDirectory, "Tools"),
            ApplicationBuildVersion.Value, H3MontageBinding.AdapterFiles(true, true, true, codec), token);
        if (codec) await SongClipDenoCodecOpsd.VerifyAsync(attempt, token, Log);
        var payload = H3MontageRunner.Request(attempt, store, job, deno.Montage, deno);
        // Build the complete score first. Cutting the board earlier would lose the opening
        // state, the scope of each reference and the voice direction from preceding shots.
        var plan = H3MontageRunner.PrepareRender(payload, attempt, script.Plan, script.ScoreBoard, script.Analysis);
        var score = payload["scoreRender"]!.AsObject();
        var original = score["shots"]![shot.Index - 1]!.DeepClone();
        Assert.AreEqual(shot.Index, original["index"]!.GetValue<int>());
        original["index"] = 1;
        score["shots"] = new JsonArray(original);
        var cut = script.Analysis with
        {
            DurationSeconds = shot.DurationSeconds, Slots = [new(1, 0, shot.DurationSeconds)], BeatTimes = []
        };
        var digest = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(command)));
        plan = plan with
        {
            InputHash = SongClipMontageProtocol.Hash(new { plan.InputHash, shot.Index, digest }),
            Shots = [shot with { Index = 1, StartSeconds = 0 }]
        };
        plan = await H3MontageRunner.PrepareWorkerRequestAsync(job, payload, plan, cut, false, true, token);
        Log($"Shot {shot.Index} at {shot.StartSeconds:F4}, {shot.DurationSeconds:F4} s. Seed {attempt.Settings.Seed}. " +
            $"References [{string.Join(",", shot.ReferenceIndices)}]. Expected prompt {digest}. Worker {worker}.");
        if (Environment.GetEnvironmentVariable("AIHUB_LIGHTPRO_TURBO_RENDER") != "1") return;
        var h3 = deno.Montage.Motion.H3;
        var request = Path.Combine(job, "request.json");
        await H3MusicRunner.RunWorkerAsync(h3.Python.Python, request, job,
            (fraction, message) => Log($"{fraction:P1} {message}"), token, montage: true, worker: worker,
            largeGrid: H3DenoMemory.NeedsGridPolicy(worker, DenoQuality.None, plan.Shots), montageLibraries: h3.Libraries);
        using var result = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job, "worker-result.json"), token));
        var receipt = result.RootElement;
        await H3MontageReceipt.ValidateAsync(receipt, request, attempt, store, plan, token);
        Assert.AreEqual(digest, receipt.GetProperty("referencePromptSha256")[0].GetString());
        var path = receipt.GetProperty("output").GetString()!;
        using var media = await VideoRuntime.ProbeAsync(path, token);
        var tracks = media.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        Assert.IsTrue(tracks.Any(t => t.GetProperty("codec_type").GetString() == "audio"));
        var video = tracks.Single(t => t.GetProperty("codec_type").GetString() == "video");
        Assert.AreEqual(attempt.Settings.Deno!.Width, video.GetProperty("width").GetInt32());
        Assert.AreEqual(attempt.Settings.Deno.Height, video.GetProperty("height").GetInt32());
        Assert.AreEqual("24/1", video.GetProperty("avg_frame_rate").GetString());
        Assert.AreEqual((int)Math.Ceiling(shot.DurationSeconds * 24 - 1e-7),
            int.Parse(video.GetProperty("nb_frames").GetString()!, System.Globalization.CultureInfo.InvariantCulture));
        var accelerated = 0;
        var steps = 0;
        foreach (var line in File.ReadLines(Path.Combine(job, "progress.jsonl")).Where(s => s.StartsWith("@motion ", StringComparison.Ordinal)))
        {
            using var item = JsonDocument.Parse(line[8..]);
            var e = item.RootElement;
            if (e.GetProperty("kind").GetString() == "deno-accelerated") accelerated += e.GetProperty("calls").GetInt32();
            if (e.GetProperty("kind").GetString() == "deno-pass") steps += e.GetProperty("steps").GetInt32();
        }
        Assert.AreEqual(11, steps);
        Assert.IsGreaterThan(0, accelerated, "The accelerated GPU path must have actually run.");
        Log($"Verified {path}. Same prompt and route. Steps {steps}. Accelerated GPU calls {accelerated}.");
    }

    private static Task ExistingConsentOnly(IReadOnlyList<string> ids, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var service = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
            Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
        var receipts = service.ReadReceipts();
        foreach (var id in ComponentLicenseService.ExpandSelection(ids, service.Entries))
        {
            var entry = service.Entries.Single(item => item.Id == id);
            if (!receipts.Any(receipt => receipt.Id == entry.Id && receipt.Terms == entry.Terms))
                throw new InvalidOperationException("Missing installed consent for " + id);
        }
        return Task.CompletedTask;
    }
}
