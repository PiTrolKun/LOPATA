using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoPreparation;
using Board = AIHub.Services.SongClip.SongClipDirectionBoard;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipPortableCheckpointTests
{
    [TestMethod]
    public void ImportedPauseSurvivesRestartWithoutSelectingOrResumingOverAnotherTask()
    {
        using var root = new VideoPreparationTests.TestFiles();
        var store = new BackgroundOperationStore(root.File("operations.json"));
        var scheduler = new BackgroundOperationController(store);
        scheduler.RegisterImportedPause("other", "Other", "first", new { X = 1 }, 5);
        var selected = scheduler.State!.Id;
        scheduler.RegisterImportedPause(H3MusicRunner.Kind, "Deno", "second", new { X = 2 }, 9);
        Assert.AreEqual(selected, scheduler.State.Id);
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            scheduler.RegisterImportedPause(H3MusicRunner.Kind, "Deno", "second", new { X = 2 }, 9));
        Assert.IsFalse(scheduler.BlocksNewWork);
        scheduler = new(store);
        scheduler.Load();
        Assert.HasCount(2, scheduler.PausedOperations);
        var imported = scheduler.FindOperations(H3MusicRunner.Kind, "second").Single();
        Assert.IsTrue(imported.UserPaused);
        Assert.AreEqual(9d, imported.ElapsedSeconds);
        scheduler.DiscardPending(imported.Id);
        Assert.IsEmpty(scheduler.FindOperations(H3MusicRunner.Kind, "second"));
        Assert.AreEqual(selected, scheduler.PausedOperations.Single().Id);
    }

    [TestMethod]
    [DataRow("Deno", false)]
    [DataRow("SS12", true)]
    [DataRow("RV91C", false)]
    [DataRow("RG91", true)]
    [DataRow("RV91", false)]
    public async Task ReopenFromAnotherDiskWithVerifiedPartialMovie(string mode, bool automatic)
    {
        var python = Environment.GetEnvironmentVariable("LOPATA_SONG_TRANSFER_PYTHON");
        if (string.IsNullOrEmpty(python))
        {
            Assert.Inconclusive("Optional cross-language checkpoint test requires a local Python interpreter.");
            return;
        }
        using var files = new VideoPreparationTests.TestFiles();
        var source = new SongClipStore(files.File("Исходный ПК"));
        var destination = new SongClipStore(files.File("Другой ПК"));
        var models = files.File("Модели 2");
        var first = new BackgroundOperationController(new(files.File("old/operations.json")));
        var schedulerStore = new BackgroundOperationStore(files.File("new/operations.json"));
        var second = new BackgroundOperationController(schedulerStore);
        var project = SongClipProject.CreateDraft();
        project.Name = "Синяя сцена";
        project.Settings.Deno = mode == "Deno" ? new() { LipSync = SongClipLipSync.Gentle } : SongClipUltra.Create(mode, 1920, 1080);
        const string role = "The guitarist performs the song under the circus lights.";
        WriteWave(files.File("audio.wav"));
        project.Song = await AttachAsync(files.File("audio.wav"), 'a');
        File.WriteAllBytes(files.File("reference.png"), Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII="));
        project.Reference = await AttachAsync(files.File("reference.png"), 'b');
        project.References = [SongClipDirectionReference.Create(project.Reference, role, new() { Role = "leadVocal" })];
        var id = Guid.NewGuid().ToString("N");
        project.PendingAttemptId = id;
        var attempt = SongClipDeno.ForNewAttempt(new(id, project.Id, project.Song, project.Reference, project.Name,
            "", "", project.Settings with { Seed = 47 }, files.File("Модели 1"), 1)
        {
            PlanningVersion = 1,
            TimingVersion = 1,
            NewDirection = true,
            References = project.References,
            Model = H3MusicRunner.ModelId
        });
        var analysis = new SongClipMontageAnalysis
        {
            DurationSeconds = 4,
            AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision,
            Slots = [new(1, 0, 2), new(2, 2, 4)]
        };
        var writer = new OutputModelUse("writer", "Writer", "1", "storyboard");
        var board = new Board.Prepared(analysis, writer, analysis.Slots.Select(slot =>
            new Board.Entry(48 * (slot.Index - 1), slot.Index, new("carry", "present", "live", 2, "Raise the guitar.")
            { Result = "The guitar is in the air.", Changes = [], Then = [] })).ToArray());
        var plan = new SongClipMontagePlan
        {
            InputHash = SongClipMontageProtocol.InputHash(attempt, analysis),
            GlobalStyle = "Deep red light and a soft glow on the velvet curtain.",
            ReferenceRoles = [new(1, "performer", role)],
            Assistants = [writer],
            Shots = [new(1, 0, 2, "<Subject 1> raises the guitar in the air.", [], "fresh", true, [1], "wide", "eye_level"),
                new(2, 2, 2, "<Subject 1> plays the guitar in the spotlight.", [], "continue", true, [1], "medium", "eye_level")]
        };
        var script = new SongClipApprovedScript(analysis, plan,
            await SongClipPortableCheckpoint.SourceBindingAsync(attempt, source, analysis, default), [writer])
        { EnglishPrompts = true, ScoreBoard = board };
        if (!automatic) attempt = attempt with { ApprovedScript = script };
        source.EnsureAttemptSnapshot(attempt);
        project.RecordRun(attempt, "running");
        source.Save(project);
        var job = source.Resolve(project.Id, "attempts/" + id);
        await H3MontageBinding.EnsureAsync(attempt, source, job, H3MontageRunner.BindingCards(attempt), default);
        if (automatic)
        {
            var input = await SongClipMontagePlanning.SourceHashAsync(attempt, source, analysis, default, null);
            const string story = "The curtain opens and the guitar player steps out into the spotlight.";
            var production = new SongClipDirectionProduction(
                new(input, story, story, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "test"), board);
            SongClipStore.Atomic(Path.Combine(job, "montage-analysis.json"), analysis);
            SongClipDirectionFiles.Write(source.Resolve(project.Id, $"direction/{id}/render.json"), plan.InputHash, production);
            var planPath = Path.Combine(job, "montage-plan.json");
            SongClipStore.Atomic(planPath, plan);
            SongClipStore.Atomic(Path.Combine(job, "montage-plan-binding.json"), new
            {
                Schema = 1,
                InputHash = SongClipMontageProtocol.Hash(new { input, production }),
                PlanSha256 = await H3MontageBinding.HashAsync(planPath, default)
            });
        }
        await WorkerAsync(python, source, attempt, script, "commit");
        first.RegisterImportedPause(H3MusicRunner.Kind, "Clip", project.Id, attempt, 17);
        var exporter = new SongClipProjectArchive(source, attempt.ModelsRoot, 1, first);
        var importer = new SongClipProjectArchive(destination, models, 2, second);
        var archive = files.File("project.zip");
        File.WriteAllText(Path.Combine(job, "montage-clips", "000002.mp4"), "uncommitted");
        var savedRun = project.LastRun!;
        project.LastRun = savedRun with { Version = "old" };
        Assert.IsFalse((await exporter.EstimateAsync(project, default)).CanResume);
        project.LastRun = savedRun;
        Assert.AreEqual(1, (await exporter.EstimateAsync(project, default)).CompletedScenes);
        await exporter.ExportAsync(project, archive, true, default);
        Assert.IsTrue(await SongClipProjectArchive.HasProgressAsync(archive, default));
        using (var zip = ZipFile.OpenRead(archive))
        {
            Assert.IsNotNull(zip.GetEntry("progress/000001.mp4"));
            Assert.IsNull(zip.GetEntry("progress/000002.mp4"));
            Assert.IsFalse(zip.Entries.Any(entry => entry.Name == "request.json" || entry.Name == "snapshot.json"));
            using var reader = new StreamReader(zip.GetEntry("progress/checkpoint.json")!.Open());
            var data = await reader.ReadToEndAsync();
            Assert.IsFalse(data.Contains("ModelsRoot") || data.Contains("ffmpeg.exe") || data.Contains("modelFolders"));
        }
        var incompatible = new SongClipProjectArchive(destination, "", 2, second);
        await Assert.ThrowsExactlyAsync<SongClipProgressUnavailableException>(() => incompatible.ImportAsync(archive, true, default));
        Assert.IsEmpty(second.PausedOperations);
        Assert.IsEmpty(destination.List());
        var copy = await importer.ImportAsync(archive, true, default);
        Assert.AreNotEqual(project.Id, copy.Id);
        Assert.AreNotEqual(id, copy.PendingAttemptId);
        Assert.AreEqual("paused", copy.LastRun!.State);
        Assert.StartsWith(destination.Folder(copy.Id), destination.Resolve(copy.Id, copy.Song));
        Assert.StartsWith(destination.Folder(copy.Id), destination.Resolve(copy.Id, copy.Reference));
        var newJob = destination.Resolve(copy.Id, "attempts/" + copy.PendingAttemptId);
        Assert.IsFalse(File.Exists(Path.Combine(newJob, "request.json")));
        var restarted = new BackgroundOperationController(schedulerStore);
        restarted.Load();
        var pause = restarted.PausedOperations.Single();
        Assert.AreEqual(copy.Id, pause.Project);
        var restored = pause.Input.Deserialize<SongClipAttempt>()!;
        Assert.AreEqual(models, restored.ModelsRoot);
        Assert.AreEqual(2, restored.Connections);
        Assert.AreEqual(47L, restored.Settings.Seed);
        Assert.AreEqual(mode == "Deno" ? null : mode, restored.Settings.Deno!.UltraProfile);
        destination.EnsureAttemptSnapshot(restored);
        await H3MontageBinding.EnsureAsync(restored, destination, newJob, H3MontageRunner.BindingCards(restored), default);
        await WorkerAsync(python, destination, restored, restored.ApprovedScript!, "resume");
        Assert.IsFalse(File.Exists(Path.Combine(newJob, "montage-clips", "000002.mp4")));
        File.AppendAllText(Path.Combine(job, "montage-clips", "000001.mp4"), "corrupted");
        Assert.IsFalse((await exporter.EstimateAsync(project, default)).CanResume);
        var normal = await importer.ImportAsync(archive, false, default);
        Assert.AreEqual("", normal.PendingAttemptId);
        Assert.HasCount(1, second.PausedOperations);

        async Task<string> AttachAsync(string localPath, char key)
        {
            if (!automatic) return await source.ImportAsync(project.Id, localPath, default);
            // The desktop links originals via source descriptors, without copying files.
            var logical = $"sources/{new string(key, 64)}.json";
            SongClipStore.Atomic(Path.Combine(source.Folder(project.Id), logical), localPath);
            return logical;
        }
    }

    private static void WriteWave(string path)
    {
        using var stream = new BinaryWriter(File.Create(path));
        stream.Write("RIFF"u8); stream.Write(64036); stream.Write("WAVEfmt "u8); stream.Write(16);
        stream.Write((short)1); stream.Write((short)1); stream.Write(8000); stream.Write(16000);
        stream.Write((short)2); stream.Write((short)16); stream.Write("data"u8); stream.Write(64000);
        stream.Write(new byte[64000]);
    }

    private static async Task WorkerAsync(string python, SongClipStore store, SongClipAttempt attempt,
        SongClipApprovedScript script, string action)
    {
        var cards = H3MontageRunner.BindingCards(attempt);
        var runtime = new ManagedPythonSelection(null!, PythonRuntimeProfile.Cuda126, python, "cuda:0", 0, "");
        var h3 = new VideoH3Environment(runtime, "libs", "comfy", "timeline", "upscaler", "", "", cards);
        var montage = new H3MontageEnvironment(new(h3, "motion", []), "any-song", "analysis", cards);
        var job = store.Resolve(attempt.ProjectId, "attempts/" + attempt.Id);
        var request = H3MontageRunner.Request(attempt, store, job, montage, new(montage, "vfx", "attention", "torch"));
        var validated = await script.ValidateAsync(attempt, store, default);
        var render = H3MontageRunner.PrepareRender(request, attempt, validated, script.ScoreBoard, script.Analysis);
        await H3MontageRunner.PrepareWorkerRequestAsync(job, request, render, script.Analysis, false,
            SongClipDeno.IsTurbo(attempt), default, SongClipVisualProtocol.Source(attempt));
        var processInfo = new ProcessStartInfo(python)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            StandardErrorEncoding = Encoding.UTF8
        };
        processInfo.ArgumentList.Add("-I");
        processInfo.ArgumentList.Add("-B");
        processInfo.ArgumentList.Add("-X");
        processInfo.ArgumentList.Add("utf8");
        processInfo.ArgumentList.Add("-c");
        processInfo.ArgumentList.Add(Worker);
        processInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "Tools"));
        processInfo.ArgumentList.Add(job);
        processInfo.ArgumentList.Add(action);
        processInfo.ArgumentList.Add(JsonSerializer.Serialize(H3MontageComponents.SourceTree.Where(file =>
            file.Path is "__init__.py" or "director_parser.py" or "audio_preprocessor.py")
            .ToDictionary(file => file.Path, file => file.Sha256.ToLowerInvariant())));
        using var process = Process.Start(processInfo)!;
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, errors);
    }

    // Only the director's prompts and component files are simulated. The host request, worker
    // state, clip commit, CPU-only MP4 encode, decoded-frame validation and restart are real.
    private const string Worker = """
        import sys, pathlib, json, hashlib, subprocess
        sys.path.insert(0, sys.argv[1])
        import song_clip_montage as m
        job = pathlib.Path(sys.argv[2])
        r = json.loads((job / "request.json").read_text(encoding="utf-8"))
        facts = m.reference_receipt(r)
        shots = m.validate_plan(r["montagePlan"], 4., r["references"])
        facts["referencePromptSha256"] = [hashlib.sha256(s["prompt"].encode()).hexdigest() for s in shots]
        identity = m.operation_identity(r, 4., {}, facts)
        identity["sourceSha256"] = json.loads(sys.argv[4])
        state = m.MontageState(job, identity, r["seed"], read_only=sys.argv[3] == "resume")
        verify = lambda path, ident: m.verify_media(r, path, ident)
        def encode(path):
            subprocess.run([r["ffmpeg"], "-loglevel", "error", "-nostdin", "-f", "lavfi", "-i",
                "color=blue:s=%sx%s:r=24"%(r["width"],r["height"]), "-frames:v", "48", "-threads", "1",
                "-c:v", "libopenh264", "-pix_fmt", "yuv420p", "-n", str(path)], check=True)
        if sys.argv[3] == "commit":
            state.commit(shots[0], state.input_hash, encode, verify,
                dict(strategy="reference", description="synthetic", referenceIndices=[1], previousFrame=False,
                     identityProfile="strict", index=1, performerVisible=True, transition="fresh"))
        else:
            saved = state.load(shots[0], state.input_hash, verify)
            assert saved and saved["identity"]["seed"] == 47 and saved["media"]["frames"] == 48
            assert state.load(shots[1], saved["data"]["sha256"], verify) is None
        """;
}
