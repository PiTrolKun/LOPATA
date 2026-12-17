using System.IO;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

[TestClass]
public sealed class SongClipUltraScreenwriterTests
{
    private const string ManualEdit = "The camera passes a red bicycle standing beside the sunlit woodland trail.";

    private static async Task<SongClipAttempt> SampleAsync(SongClipStore store)
    {
        var id = Guid.NewGuid().ToString("N");
        Directory.CreateDirectory(store.Folder(id));
        return await SongClipUltraBenchmark.CreateAttemptAsync(store, id, store.Root, 4, 1920, 1080, CancellationToken.None);
    }

    [TestMethod]
    public async Task LegacyManualEditSurvivesUltraProfilesSizeAndReturnWithStrictRenderIdentity()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var sample = await SampleAsync(store);
        var project = SongClipProject.CreateDraft();
        project.Id = sample.ProjectId;
        project.Song = sample.Song;
        project.Name = sample.Name;
        project.Settings = sample.Settings with { Deno = new() { Accelerate = true, Turbo = true } };
        var legacy = sample with
        {
            Settings = project.Settings with { Deno = project.Settings.Deno! with { LipSync = SongClipLipSync.Gentle } },
            ApprovedScript = null
        };
        var (analysis, plan) = SongClipUltraBenchmark.SamplePlan(legacy);
        var binding = await SongClipScreenwriter.SourceBindingAsync(legacy, store, analysis, CancellationToken.None);
        var version = new SongClipScriptVersion { Model = "fixture", Complete = true };
        version.AcceptPrefix(plan);
        version.Scenes.Single().Add(new(ManualEdit, null));
        var old = new SongClipScreenwriterState { Analysis = analysis, SourceBinding = binding, Versions = [version] };
        SongClipStore.Atomic(store.Resolve(project.Id, "screenwriter/script.json"), old);
        var submitted = legacy with { ApprovedScript = new(analysis, plan, binding, []) };
        await submitted.ApprovedScript!.ValidateAsync(submitted, store, CancellationToken.None);

        SongClipUltraSwitch.Enter(project, SongClipUltraSwitch.Selection(project, portrait: false));
        store.Save(project);
        var balance = await ReadAndApprove(project.Settings);
        var details = await ReadAndApprove(project.Settings with { Deno = SongClipUltra.Create("RV91", 1080, 1920) });
        Assert.AreNotEqual(balance.ApprovedScript!.Plan.InputHash, details.ApprovedScript!.Plan.InputHash);
        // Even a correct source binding must not authorize another renderer's plan.
        var mixed = details.ApprovedScript with { Plan = balance.ApprovedScript.Plan };
        await Assert.ThrowsExactlyAsync<InvalidDataException>(() => mixed.ValidateAsync(details, store, CancellationToken.None));

        SongClipUltraSwitch.Leave(project);
        store.Save(project);
        await ReadAndApprove(project.Settings with { Deno = new(3840, 2160) { LipSync = SongClipLipSync.Enhanced } });
        await submitted.ApprovedScript.ValidateAsync(submitted, store, CancellationToken.None);

        async Task<SongClipAttempt> ReadAndApprove(SongClipSettings settings)
        {
            var input = legacy with { Settings = settings };
            var script = new SongClipScreenwriter(input, store);
            await script.TryLoadAsync(CancellationToken.None);
            Assert.AreEqual(binding, script.State?.SourceBinding);
            var restored = script.State!.Selected!;
            Assert.AreEqual(version.Id, restored.Id);
            Assert.HasCount(2, restored.Scenes.Single().Revisions);
            var approved = script.Approve(restored);
            var validated = await approved.ApprovedScript!.ValidateAsync(approved, store, CancellationToken.None);
            Assert.AreEqual(ManualEdit, validated.Shots.Single().Prompt);
            Assert.AreEqual(SongClipMontageProtocol.InputHash(input, analysis), validated.InputHash);
            return approved;
        }
    }

    [TestMethod]
    public async Task RenderChangesDoNotBypassSourceAndEditedTimingValidation()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.Root);
        var sample = await SampleAsync(store);
        var analysis = sample.ApprovedScript!.Analysis;
        var reference = store.Resolve(sample.ProjectId, "scene.png");
        File.WriteAllBytes(reference, [1, 2, 3]);
        var input = sample with
        {
            ApprovedScript = null, Lyrics = "Original lyric", Timings = "[00:01.00]Original lyric",
            Reference = "scene.png", References = [new("scene.png", "world", "The forest trail")]
        };
        var stored = new SongClipScreenwriterState
        {
            Analysis = analysis, BindingSettings = input.Settings,
            SourceBinding = await SongClipScreenwriter.SourceBindingAsync(input, store, analysis, CancellationToken.None)
        };
        var path = store.Resolve(input.ProjectId, "screenwriter/script.json");
        SongClipStore.Atomic(path, stored);
        var next = input with { Settings = input.Settings with { Deno = SongClipUltra.Create("RG91", 3840, 2160) } };
        var original = File.ReadAllText(path);
        await RejectAsync(next with { Settings = next.Settings with { Prompt = "A different direction." } });
        await RejectAsync(next with { Timings = "[00:02.00]Original lyric" });
        await RejectAsync(next with { Lyrics = "New lyrics" });
        File.WriteAllBytes(reference, [1, 2, 4]);
        await RejectAsync(next);
        File.WriteAllBytes(reference, [1, 2, 3]);
        var song = store.Resolve(input.ProjectId, input.Song);
        var audio = File.ReadAllBytes(song);
        audio[^1] ^= 1;
        File.WriteAllBytes(song, audio);
        await RejectAsync(next);
        audio[^1] ^= 1;
        File.WriteAllBytes(song, audio);
        var invalid = new SongClipScriptVersion { Model = "fixture", Complete = true };
        invalid.AcceptPrefix(sample.ApprovedScript.Plan);
        invalid.Timing = new(new(analysis.Slots, [2]), [new(analysis.Slots, [])]);
        stored.Versions.Add(invalid);
        SongClipStore.Atomic(path, stored);
        var rejected = await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            new SongClipScreenwriter(next, store).TryLoadAsync(CancellationToken.None));
        Assert.AreEqual("SongClip.Screenwriter.TimingInvalid", rejected.Message);

        async Task RejectAsync(SongClipAttempt changed)
        {
            var script = new SongClipScreenwriter(changed, store);
            await script.TryLoadAsync(CancellationToken.None);
            Assert.IsNull(script.State);
            Assert.AreEqual(original, File.ReadAllText(path));
        }
    }
}
