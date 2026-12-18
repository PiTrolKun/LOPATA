using System.IO;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using AIHub.Controls;
using AIHub.Models;
using AIHub.Services;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class MusicHybridPhysicalTests
{
    [STATestMethod]
    public void FullAutomaticSongFromWorkspace()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_HYBRID_MODELS");
        var dir = Environment.GetEnvironmentVariable("LOPATA_HYBRID_WORKSPACE");
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(dir)) Assert.Inconclusive("Local music fixtures required.");
        Directory.CreateDirectory(dir);
        var projects = new MusicProjects(Path.Combine(dir, "projects"));
        var jobs = new MusicGenerationJobs(Path.Combine(dir, "jobs"));
        var localizer = new LocalizationService();
        localizer.Load("ru");
        var covers = new MusicCoverStore(Path.Combine(dir, "covers"));
        covers.SetEnabled("LOPATA", "Город за окном", false);
        using var view = new MusicWorkspaceControl(projects, jobs, new(Path.Combine(dir, "output.json")), coverStore: covers);
        view.Localize(localizer.T);
        view.ConfigureOutput(dir, _ => { });
        var defaults = MusicHybridSettings.Defaults();
        defaults.Values["lm_seed"] = 190713;
        defaults.Values["seed"] = 82463;
        view.Generation.ConfigureVariation(MusicHybridCatalog.Variation, defaults);
        view.Session.ModelChanged();
        view.ConfigureGeneration(root, localizer.T);
        view.Generation.SetOptions(new("Город за окном", 1, null) { Artist = "LOPATA", Output = new() { Format = MusicAudioFormat.Mp3 } });
        var wishes = new MusicPreferences();
        wishes.Select("genres", ["synth-pop"]);
        view.Wishes.Apply(wishes);
        view.Editor.Lyrics = "[Verse]\nЕдет город за окном,\nМы с тобой вдвоём поём.\nВетер путает слова,\nНочь сегодня коротка.\n\n[Chorus]\nСлышишь, слышишь этот бит?\nДаже мост под ним дрожит!\nДо рассвета, до утра\nНам с тобой домой пора.";
        Assert.IsTrue(view.Editor.CanGenerate);
        var controls = ScenarioNavigationTests.LogicalDescendants(view).ToArray();
        var terminal = controls.OfType<TextBox>().Single(x => AutomationProperties.GetAutomationId(x) == "Music.Status.Log");
        var badges = Enumerable.Range(1, 3).Select(i => controls.OfType<StackPanel>()
            .Single(x => AutomationProperties.GetAutomationId(x) == "Music.Hybrid.Step." + i)).ToArray();
        using var log = File.CreateText(Path.Combine(dir, "ui.log"));
        log.AutoFlush = true;
        var states = new HashSet<string>();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        var deadline = DateTime.UtcNow.AddMinutes(6);
        var frame = new DispatcherFrame();
        // Start on the WPF message loop, as the real button does, so awaits return to the owning thread.
        var generation = view.Dispatcher.InvokeAsync(view.Generation.StartPause!).Task.Unwrap();
        timer.Tick += (_, _) => {
            var state = string.Join("/", badges.Select(b => b.Tag));
            if (states.Add(state)) log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {state}");
            if (generation.IsCompleted || DateTime.UtcNow > deadline) frame.Continue = false;
        };
        timer.Start();
        try { Dispatcher.PushFrame(frame); }
        finally { timer.Stop(); log.WriteLine(terminal.Text); }
        Assert.IsTrue(generation.IsCompleted, "Workspace timeout");
        generation.GetAwaiter().GetResult();
        Assert.AreEqual(MusicGenerationStage.Completed, view.Status.Telemetry.Snapshot.Stage, terminal.Text);
        Assert.IsTrue(states.Contains("done/done/done"));
        for (var i = 0; i < 3; i++) Assert.IsTrue(states.Any(state => state.Split('/')[i] == "running"));
        var result = view.Tracks.SessionTracks.Single();
        Assert.IsTrue(File.Exists(result.Path));
        var job = jobs.Load(result.JobId!);
        Assert.IsTrue(job.DurationAutomatic);
        Assert.AreEqual(defaults.Hybrid, job.Expert.Hybrid);
    }

    [STATestMethod]
    public void ReopenHybridProjectFromDisk()
    {
        var dir = Environment.GetEnvironmentVariable("LOPATA_HYBRID_REOPEN");
        if (string.IsNullOrEmpty(dir)) Assert.Inconclusive("Use an isolated FullAutomaticSongFromWorkspace result.");
        var projects = new MusicProjects(Path.Combine(dir, "projects"));
        var jobs = new MusicGenerationJobs(Path.Combine(dir, "jobs"));
        var localizer = new LocalizationService();
        localizer.Load("ru");
        var covers = new MusicCoverStore(Path.Combine(dir, "covers"));
        covers.SetEnabled("LOPATA", "Город за окном", false);
        using var view = new MusicWorkspaceControl(projects, jobs, new(Path.Combine(dir, "output.json")), coverStore: covers);
        view.Localize(localizer.T);
        view.ConfigureOutput(dir, _ => { });
        var project = projects.List().Single();
        view.Projects.Open(project.Id);
        var track = view.Tracks.SessionTracks.Single();
        var job = jobs.Load(track.JobId!);
        Assert.AreEqual(job.Id, view.Projects.Current.Steps.Single().JobId);
        Assert.AreEqual(MusicProjectOutcome.Completed, view.Projects.Current.Steps.Single().Outcome);
        Assert.AreEqual(MusicHybridCatalog.Variation, view.Generation.Variation);
        Assert.AreEqual(job.Expert.Hybrid, view.Generation.ExpertSettings.Hybrid);
        Assert.AreEqual(job.Lyrics.ReplaceLineEndings(), view.Editor.Lyrics.ReplaceLineEndings());
        Assert.IsTrue(File.Exists(track.Path));
        Assert.IsTrue(MusicHybridWorker.HasCheckpoints(jobs.HybridRequestPath(job.Id, 0)));
    }

    // Opt-in with installed BF16 components and an isolated result folder. No acquisition.
    [TestMethod]
    public async Task RunSelectedHybridRoutes()
    {
        var root = Environment.GetEnvironmentVariable("LOPATA_HYBRID_MODELS");
        var folder = Environment.GetEnvironmentVariable("LOPATA_HYBRID_PROOF");
        if (string.IsNullOrEmpty(root) || string.IsNullOrEmpty(folder)) Assert.Inconclusive("Local music fixtures required.");
        using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = limit.Token;
        Directory.CreateDirectory(folder);
        using var log = File.CreateText(Path.Combine(folder, "pipeline.log"));
        log.AutoFlush = true;
        void Record(string line) { lock (log) log.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {line}"); }
        var jobs = new MusicGenerationJobs(Path.Combine(folder, "jobs"));
        await MusicAudioRuntime.Default.PrepareAsync(token);
        foreach (var route in (Environment.GetEnvironmentVariable("LOPATA_HYBRID_ROUTES") ?? "AYY,YAY").Split(','))
        {
            var expert = MusicHybridSettings.Defaults() with { Hybrid =
                new(route[0] == 'Y', route[1] == 'Y', route[2] == 'Y', true, route[1] == 'Y') };
            expert.Values["lm_seed"] = 190713;
            expert.Values["seed"] = 82463;
            var job = jobs.Create(root, folder, route, 1, 30,
                "Upbeat melodic synth-pop, bright female lead singing in Russian, crisp steady dance beat, warm bass guitar, sparkling synth hook, 120 BPM, start with vocals, short catchy chorus",
                "[Verse]\nЕдет город за окном,\nМы с тобой вдвоём поём.\nВетер путает слова,\nНочь сегодня коротка.\n\n[Chorus]\nСлышишь, слышишь этот бит?\nДаже мост под ним дрожит!\nДо рассвета, до утра\nНам с тобой домой пора.",
                expert: expert, wishes: MusicWishSnapshot.Capture(new()), artist: "LOPATA",
                outputSettings: new() { Format = MusicAudioFormat.Mp3 });
            Record($"{route} {job.Id}");
            if (route == "YAY")
            {
                using var interruption = CancellationTokenSource.CreateLinkedTokenSource(token);
                var worker = new MusicHybridWorker(root);
                worker.Log += Record;
                worker.Step += (step, state) => { if (step == 2 && state == "done") interruption.Cancel(); };
                try
                {
                    await new MusicGenerationRunner(jobs, worker).RunAsync(job.Id, interruption.Token);
                    Assert.Fail("Missed interruption");
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { Record("Interrupted after stage 2"); }
                Assert.IsTrue(MusicHybridWorker.HasCheckpoints(jobs.HybridRequestPath(job.Id, 0)));
                Assert.IsFalse(File.Exists(job.Variants[0].ResultPath));
            }
            var completed = await Run(job, route == "YAY");
            if (route != "AYY") continue;
            var previous = completed.Variants.Single();
            foreach (var ftw in new[] { false, true })
            {
                var panel = expert with { Hybrid = expert.Hybrid! with { SoundFtw = ftw, StudioDecoder = ftw } };
                var replay = await MusicHybridTakes.RenderAgainAsync(jobs, completed, 0, panel, folder, false, token);
                var next = (await Run(replay, true)).Variants.Single();
                Assert.AreNotEqual(previous.ResultPath, next.ResultPath);
                Assert.AreNotEqual(previous.SoundSeed, next.SoundSeed);
                Assert.AreEqual(previous.LanguageSeed, next.LanguageSeed);
                Assert.AreEqual(Receipt(previous).GetProperty("codes_sha256").GetString(),
                    Receipt(next).GetProperty("codes_sha256").GetString());
                Assert.IsTrue(File.Exists(previous.ResultPath));
            }
        }

        static JsonElement Receipt(MusicGenerationVariant take) =>
            JsonSerializer.Deserialize<JsonElement>(take.ExecutionReceipt!);
        async Task<MusicGenerationJob> Run(MusicGenerationJob job, bool reused)
        {
            var events = new List<string>();
            var preview = 0;
            var worker = new MusicHybridWorker(root);
            worker.Log += Record;
            worker.Step += (step, state) => { lock (events) events.Add(step + state); Record($"{step} {state}"); };
            worker.Preview += (bytes, _, _) => Interlocked.Add(ref preview, bytes.Length);
            await new MusicGenerationRunner(jobs, worker).RunAsync(job.Id, token);
            var saved = await MusicOutputPublisher.VerifyCompletedAsync(jobs, job.Id, 0, token);
            var take = saved.Variants.Single();
            Record($"Published {take.ResultPath}, {take.DurationSeconds:F2}s, preview {preview}");
            var receipt = Receipt(take);
            Assert.IsTrue(MusicGenerationJobs.ResultVisible(take));
            Assert.AreEqual(reused, receipt.GetProperty("reused")[1].GetBoolean());
            Assert.AreEqual(reused, receipt.GetProperty("reused")[0].GetBoolean());
            Assert.AreEqual(25, receipt.GetProperty("code_rate").GetInt32());
            Assert.IsTrue(take.DurationSeconds is > 0 and <= 30.1);
            for (var i = 1; i <= 3; i++)
            {
                Assert.IsTrue(events.Contains(i + "done"));
                Assert.AreEqual(!reused || i == 3, events.Contains(i + "running"));
            }
            Assert.AreEqual(!saved.Expert.Hybrid!.SoundFtw, preview > 0);
            return saved;
        }
    }
}
