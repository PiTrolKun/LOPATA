using System.IO;
using System.Text.Json;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

/// <summary>Isolated replay of an approved Deno script using its original installed writer.</summary>
[TestClass, DoNotParallelize]
public sealed class SongClipVocalDirectionInstalledTests
{
    [TestMethod, TestCategory("InstalledRuntime")]
    public async Task ReplayApprovedSongWithVocalDirections()
    {
        var file = Environment.GetEnvironmentVariable("LOPATA_VOCAL_REPLAY_JOB");
        if (string.IsNullOrEmpty(file)) { Assert.Inconclusive("Requires an explicitly selected local job."); return; }
        var output = Environment.GetEnvironmentVariable("LOPATA_VOCAL_REPLAY_OUTPUT");
        Assert.IsFalse(string.IsNullOrEmpty(output));
        Assert.IsFalse(Directory.Exists(output));
        using var json = JsonDocument.Parse(await File.ReadAllTextAsync(file));
        var attempt = json.RootElement.GetProperty("input").Deserialize<SongClipAttempt>()!;
        var approved = attempt.ApprovedScript!;
        var writer = approved.Plan.Assistants.Single().Id;
        var source = SongClipVisualProtocol.Source(attempt);
        var before = approved.Plan.Shots.Select(shot => SongClipVocalDirection.ForRender(source, shot)).ToArray();
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "previous-for-render.json"), JsonSerializer.Serialize(before));
        var input = attempt with { ApprovedScript = null, Settings = attempt.Settings with { Seed = 0 } };
        var binding = SongClipMontageProtocol.InputHash(input, approved.Analysis);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        await using var model = new SongClipScreenwriterModel();
        await model.WarmAsync(input, writer, deadline.Token);
        var call = 0;
        var plan = await SongClipMontagePlanning.EnsureCoreAsync(input, output, approved.Analysis, binding,
            async (system, body, schema, ct) =>
            {
                await File.WriteAllTextAsync(Path.Combine(output, $"input-{++call:D3}.json"), body, ct);
                return await model.GenerateAsync(system, body, schema, SongClipPlannerRecovery.Reserve(body), ct);
            }, (_, _) => { }, deadline.Token, prepareStory: true, growBatches: true,
            acceptedPrefix: _ => { }, plannerId: writer, englishPrompts: true);
        Assert.AreEqual(approved.Analysis.Slots.Length, plan.Shots.Length);
        foreach (var shot in plan.Shots.Where(shot => shot.PerformerVisible))
            SongClipVocalDirection.For(source, approved.Analysis.Slots[shot.Index - 1])
                .CheckDraft(shot.Index, shot.Prompt, retry: false);
    }
}
