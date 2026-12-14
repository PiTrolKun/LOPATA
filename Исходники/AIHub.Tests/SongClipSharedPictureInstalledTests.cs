using System.IO;
using System.Text.Json;
using AIHub.Services;
using AIHub.Services.SongClip;
using AIHub.Services.VideoEditor;

namespace AIHub.Tests;

[TestClass, DoNotParallelize]
public sealed class SongClipSharedPictureInstalledTests
{
    private sealed record Fixture(string ModelsRoot, string Song, string Reference, string Prompt, string GlobalStyle, OutputModelUse Planner);

    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task OriginalAndAvatarRenderTogetherFromOnePicture()
    {
        if (Environment.GetEnvironmentVariable("LOPATA_SONG_SHARED_PICTURE_FIXTURE") is not { Length: > 0 } fixturePath)
        {
            Assert.Inconclusive("An explicit local one-shot fixture is required.");
            return;
        }
        var fixture = JsonSerializer.Deserialize<Fixture>(await File.ReadAllTextAsync(fixturePath))!;
        var outputRoot = Path.GetDirectoryName(Path.GetFullPath(fixturePath))!;
        var store = new SongClipStore(Path.Combine(outputRoot, "projects"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        var token = deadline.Token;
        using var audit = ComponentAudit.UseTestStore(ComponentAudit.StoreDirectory, enabled: false);
        var previousGate = ComponentLicenseGate.ConfirmAsync;
        ComponentLicenseGate.ConfirmAsync = ExistingConsentOnly;
        try
        {
            var settings = new SongClipSettings {
                Seed = 742, Fps = 24, Motion = new() { Mode = SongClipDeno.Mode },
                Deno = new(1920, 1080) { Accelerate = true, Turbo = true, LipSync = SongClipLipSync.Enhanced }
            };
            var project = new SongClipProject { Name = "H3 shared picture · four-second render", Settings = settings,
                Model = H3MusicRunner.ModelId };
            project.Song = await store.ImportAsync(project.Id, fixture.Song, token);
            project.Reference = await store.ImportAsync(project.Id, fixture.Reference, token);
            project.References = [new(project.Reference, "performer", "Исполнитель поёт рядом со своим игровым двойником.")];
            var attempt = new SongClipAttempt(Guid.NewGuid().ToString("N"), project.Id, project.Song, project.Reference,
                project.Name, "", "", settings, fixture.ModelsRoot, 2) {
                Model = project.Model, PlanningVersion = 1, DenoRevision = 1, References = project.References
            };
            using var audio = await VideoRuntime.ProbeAsync(fixture.Song, token);
            var duration = double.Parse(audio.RootElement.GetProperty("format").GetProperty("duration").GetString()!,
                System.Globalization.CultureInfo.InvariantCulture);
            Assert.AreEqual(4.0, duration, .04);
            var analysis = new SongClipMontageAnalysis {
                DurationSeconds = duration, Slots = [new(1, 0, duration)], AnalyzerRevision = SongClipMontageProtocol.UpstreamRevision
            };
            var roles = new[] {new SongClipReferenceRole(1, "performer", "The live-action singer performs in the shot.")};
            var shot = new SongClipMontageShot(1, 0, duration, fixture.Prompt, [], "fresh", true, [1], "medium", "eye_level");
            var plan = new SongClipMontagePlan {
                GlobalStyle = fixture.GlobalStyle, Shots = [shot], Assistants = [fixture.Planner], ReferenceRoles = roles,
                InputHash = SongClipMontageProtocol.InputHash(attempt, analysis)
            };
            var binding = await SongClipScreenwriter.SourceBindingAsync(attempt, store, analysis, token);
            attempt = attempt with { ApprovedScript = new(analysis, plan, binding, [fixture.Planner]) { EnglishPrompts = true } };
            project.PendingAttemptId = attempt.Id;
            store.Save(project);
            store.EnsureAttemptSnapshot(attempt);

            var job = store.Resolve(project.Id, "attempts/" + attempt.Id);
            Console.WriteLine(job);
            var result = await H3MusicRunner.RunAsync(attempt, store,
                (fraction, message) => Console.WriteLine($"{fraction:P0} {message}"), token);
            var output = store.Resolve(project.Id, result.File);
            using var receipt = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(job, "worker-result.json"), token));
            Assert.AreEqual(1, receipt.RootElement.GetProperty("shotReceipts")[0].GetProperty("route")
                .GetProperty("referenceIndices").GetArrayLength());
            using var video = await VideoRuntime.ProbeAsync(output, token);
            Assert.IsTrue(video.RootElement.GetProperty("streams").EnumerateArray()
                .Any(stream => stream.GetProperty("codec_type").GetString() == "audio"));
            SongClipStore.Atomic(Path.Combine(outputRoot, "result.json"), new { output, job, seconds = result.Seconds });
            Console.WriteLine(output);
        }
        finally { ComponentLicenseGate.ConfirmAsync = previousGate; }
    }

    private static Task ExistingConsentOnly(IReadOnlyList<string> ids, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var service = new ComponentLicenseService(Path.Combine(AppContext.BaseDirectory, "Licenses"),
            Path.Combine(AppDataPaths.BaseDirectory, "Licenses", "receipts.json"));
        var receipts = service.ReadReceipts();
        var entries = service.Entries;
        foreach (var id in ComponentLicenseService.ExpandSelection(ids, entries))
        {
            var entry = entries.SingleOrDefault(item => item.Id == id)
                ?? throw new InvalidOperationException("Unregistered component license: " + id);
            if (!receipts.Any(receipt => receipt.Id == entry.Id && receipt.Terms == entry.Terms))
                throw new InvalidOperationException("Existing consent required for: " + id);
        }
        return Task.CompletedTask;
    }
}
