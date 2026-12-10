using System.IO;
using System.IO.Compression;
using System.Text.Json;
using AIHub.Models;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipRetirementTests
{
    [TestMethod]
    [DataRow("glitchframe", null, true)]
    [DataRow(H3MusicRunner.ModelId, null, true)]
    [DataRow(H3MusicRunner.ModelId, "connected", true)]
    [DataRow(H3MusicRunner.ModelId, "montage", true)]
    [DataRow(GeekatplayRunner.ModelId, null, true)]
    [DataRow(H3MusicRunner.ModelId, SongClipDeno.Mode, false)]
    [DataRow(PiH3Components.ModelId, null, false)]
    public void RestoredQueueStopsOnlyRetiredSongClipAttempts(string model, string? mode, bool retired)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var project = new SongClipProject { Model = model, Name = "Existing project",
            Settings = new() { Motion = new() { Mode = mode } } };
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, "", "", project.Name,
            "", "", project.Settings, "", 4) { Model = model };
        project.PendingAttemptId = attempt.Id;
        project.Results.Add(new("result", "results/keep.mp4", model, 5, DateTimeOffset.UtcNow));
        store.Save(project);
        store.EnsureAttemptSnapshot(attempt);
        var snapshot = store.Resolve(project.Id, $"attempts/{attempt.Id}/snapshot.json");
        var oldBytes = File.ReadAllBytes(snapshot);
        var background = new BackgroundOperationStore(files.File("background/operation.json"));
        var state = new BackgroundOperationState
        {
            Kind = model == H3MusicRunner.ModelId ? H3MusicRunner.Kind : SongClipAttempt.Kind,
            Title = project.Name, Project = project.Id, Input = JsonSerializer.SerializeToElement(attempt),
            Phase = BackgroundOperationPhase.Paused, UserPaused = true
        };
        background.Save(state);
        var controller = new BackgroundOperationController(background);
        controller.Load();
        Assert.HasCount(1, controller.PendingOperations);

        SongClipAttemptRetirement.StopQueued(controller, store);
        Assert.HasCount(retired ? 0 : 1, controller.PendingOperations);
        var loaded = store.Load(project.Id);
        Assert.AreEqual(retired ? "" : attempt.Id, loaded.PendingAttemptId);
        Assert.HasCount(1, loaded.Results);
        CollectionAssert.AreEqual(oldBytes, File.ReadAllBytes(snapshot));
        if (retired)
        {
            Assert.AreEqual(BackgroundOperationPhase.Canceled, controller.State?.Phase);
            var error = Assert.ThrowsExactly<InvalidOperationException>(() =>
                SongClipAutomaticPreparation.PrepareIfNeeded(attempt, _ => throw new AssertFailedException("Retired download")));
            Assert.AreEqual(SongClipVariantCatalog.RetiredMessageKey, error.Message);
        }
    }

    [TestMethod]
    public void FreshDenoDraftKeepsHistoricalDefaultsReadable()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var draft = SongClipProject.CreateDraft();
        Assert.AreEqual(H3MusicRunner.ModelId, draft.Model);
        Assert.AreEqual(SongClipDeno.Mode, draft.Settings.Motion.Mode);
        Assert.AreEqual(new SongClipDenoSettings(), draft.Settings.Deno);
        Assert.IsFalse(store.SaveDraft(draft));
        Assert.IsEmpty(store.List());
        Assert.AreEqual("glitchframe", JsonSerializer.Deserialize<SongClipProject>("{}")!.Model);
    }

    [TestMethod]
    public async Task CleanupSkipsChangedOrUnownedFilesAndRemovesManagedPartial()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var library = new ManagedModelLibraryStore(files.File("library"));
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), enabled: false);
        var appData = files.File("app-data");
        var card = GlitchframeComponents.RetiredSource(files.File("separate-models"));
        var archive = Path.Combine(card.InstallDirectory, "glitchframe.zip");
        Directory.CreateDirectory(card.InstallDirectory);
        File.WriteAllBytes(archive, [7, 8, 9]);
        File.WriteAllBytes(archive + ".part", [1, 2]);
        File.WriteAllBytes(archive + ".part.segment.personal", [5]);
        library.Upsert(card);

        var busy = new DelegateModelUsageGuard(_ => true);
        Assert.AreEqual(0L, await RetiredGlitchframeCleanup.RunAsync(library, appData, busy, CancellationToken.None));
        Assert.IsTrue(File.Exists(archive + ".part"));

        var guard = new NullModelUsageGuard();
        Assert.AreEqual(2L, await RetiredGlitchframeCleanup.RunAsync(library, appData, guard, CancellationToken.None));
        Assert.IsFalse(File.Exists(archive + ".part"));
        CollectionAssert.AreEqual(new byte[] { 7, 8, 9 }, File.ReadAllBytes(archive));
        Assert.IsTrue(File.Exists(archive + ".part.segment.personal"));
        Assert.AreEqual(0L, await RetiredGlitchframeCleanup.RunAsync(library, appData, guard, CancellationToken.None));
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    [DataRow(SongClipDeno.Mode)]
    [DataRow(PiH3Components.VariantId)]
    public async Task RetainedVariantRendersAShortSong(string id)
    {
        if (Environment.GetEnvironmentVariable("LOPATA_SONGCLIP_SMOKE_MODELS") is not { Length: > 0 } models)
        {
            Assert.Inconclusive("Set LOPATA_SONGCLIP_SMOKE_MODELS to verify installed renderers.");
            return;
        }

        var variant = SongClipVariantCatalog.Find(id);
        var settings = id == SongClipDeno.Mode ? SongClipProject.DefaultDenoSettings() : new SongClipSettings
            { Geek = new() { PiH3Steps = 2, ClipSeconds = 5 } };
        settings.Prompt = "An animated night skyline, a small blue light moving across rooftops.";
        var cards = SongClipVariantCatalog.Cards(id, models);
        var missing = SongClipVariantCatalog.DescribeFiles(cards).Where(file => !File.Exists(file.Path)
            || new FileInfo(file.Path).Length != file.File.SizeBytes).Select(file => file.Card.ModelArtifactId).Distinct().ToArray();
        if (missing.Length > 0)
        {
            Assert.Inconclusive("Missing local components: " + string.Join(", ", missing));
            return;
        }

        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var source = files.File("source.wav");
        WriteShortAudio(source);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8));
        var token = deadline.Token;
        var project = new SongClipProject
        {
            Model = variant.Model, Name = "Synthetic clip check", Settings = settings,
            Lyrics = "Blue lights rise across the night.",
            Timings = "[00:00.15]Blue lights rise across the night."
        };
        project.Song = await store.ImportAsync(project.Id, source, token);
        store.Save(project);
        var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, project.Song, "",
            project.Name, project.Lyrics, project.Timings, settings with { Seed = 74 }, models, 4)
        {
            Model = variant.Model, PlanningVersion = 1, References = [],
            MaintenanceComfy = AIHub.Services.VideoPreparation.VideoH3RuntimeCatalog.UsesMaintenanceComfy
        };
        store.EnsureAttemptSnapshot(attempt);
        void Progress(double progress, string status) => Console.WriteLine($"{id}: {progress:P0} {status}");
        var result = id == SongClipDeno.Mode
            ? await H3MusicRunner.RunAsync(attempt, store, Progress, token)
            : await GeekatplayRunner.RunAsync(attempt, store, Progress, token);
        using var media = await VideoRuntime.ProbeAsync(store.Resolve(project.Id, result.File), token);
        Assert.IsTrue(media.RootElement.GetProperty("streams").EnumerateArray()
            .Any(stream => stream.GetProperty("codec_type").GetString() == "audio"));
        Assert.AreEqual(3d, result.Seconds, .15);
        Assert.AreEqual(variant.Model, result.Model);
    }

    private static void WriteShortAudio(string path)
    {
        const int rate = 44100, samples = 3 * rate;
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write("RIFF"u8); writer.Write(36 + samples * 2); writer.Write("WAVEfmt "u8);
        writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2);
        writer.Write((short)2); writer.Write((short)16); writer.Write("data"u8); writer.Write(samples * 2);
        for (var index = 0; index < samples; index++)
        {
            var seconds = index / (double)rate;
            writer.Write((short)(3200 * Math.Sin(seconds * 220 * Math.Tau) * Math.Exp(-(seconds % .5) * 8)));
        }
    }

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task CopiedLegacyDistributionCleansOnlyThePinnedArchiveAndExtractedTree()
    {
        if (Environment.GetEnvironmentVariable("LOPATA_SONGCLIP_RETIRED_ARCHIVE") is not { Length: > 0 } source)
        {
            Assert.Inconclusive("Set LOPATA_SONGCLIP_RETIRED_ARCHIVE to verify a local copy of the retired download.");
            return;
        }
        using var files = new VideoPreparationTests.TestFiles();
        var library = new ManagedModelLibraryStore(files.File("library"));
        using var audit = ComponentAudit.UseTestStore(files.File("audit"), enabled: false);
        var appData = files.File("app-data");
        var card = GlitchframeComponents.RetiredSource(files.File("separate-models"));
        var runtime = Path.Combine(appData, "SongClip", "Runtime", "source", card.Revision);
        var archive = Path.Combine(card.InstallDirectory, "glitchframe.zip");
        Directory.CreateDirectory(card.InstallDirectory);
        File.Copy(source, archive);
        ZipFile.ExtractToDirectory(archive, runtime);
        var keep = Path.Combine(runtime, "personal-note.txt");
        File.WriteAllText(keep, "Keep");
        library.Upsert(card);
        var guard = new NullModelUsageGuard();

        Assert.AreEqual(6_947_064L, await RetiredGlitchframeCleanup.RunAsync(library, appData, guard, CancellationToken.None));
        Assert.IsFalse(File.Exists(archive));
        Assert.AreEqual("Keep", File.ReadAllText(keep));
        Assert.IsTrue(File.Exists(source));
        Assert.AreEqual(0L, await RetiredGlitchframeCleanup.RunAsync(library, appData, guard, CancellationToken.None));
    }
}
