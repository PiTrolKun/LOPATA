using System.IO;
using AIHub.Services.SongClip;

namespace AIHub.Services.Diagnostics;

internal static class MaterialsStand
{
    internal static async Task RunAsync(StandRun run, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        run.Begin("prepare");
        Lopata.Updates.SafeUpdatePath.RejectLinks(run.Folder);
        if (Directory.Exists(run.Folder) || File.Exists(run.Folder)) run.Unavailable("Mismatch");
        if (new DriveInfo(Path.GetPathRoot(run.Folder)!).AvailableFreeSpace < 8 * 1024 * 1024) run.Unavailable("MaterialsSpace");
        var store = new SongClipStore(run.Folder);
        // Only the synthetic source files and storyboard are shared with CLIP-01. No worker is started.
        var input = await ClipStandFixture.CreateAsync(store, "", 1, token);
        var id = input.ProjectId;
        var song = store.Resolve(id, input.Song);
        var image = store.Resolve(id, input.Reference);
        var audioHash = await H3MontageBinding.HashAsync(song, token);
        var imageHash = await H3MontageBinding.HashAsync(image, token);
        var script = input.ApprovedScript!;
        if (input.References is not [var reference] || reference.Direction == null) throw new StandFailure("Materials");
        var draft = new LightProDraft
        {
            Step = 12, Intent = input.Settings.Prompt, Story = input.Settings.Prompt, StoryChecked = true,
            SongHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(song, token),
            InputSnapshot = input with { LightPro = true }, MaterialSummary = reference.Description,
            Materials = new()
            {
                Duration = ClipStandFixture.Seconds,
                Parts = [new() { Id = "V1", Name = "Lead" }, new() { Id = "V2", Name = "Chorus" }],
                Cards = [new() { Id = reference.Direction.EntityId, Name = "Puppet", Parts = ["V1"], Files = [reference.File] }]
            },
            Production = new()
            {
                Script = script,
                Scenes = [new(1, 0, ClipStandFixture.Seconds, "", "", "", "Sing", "Bow", "close_up",
                    script.Plan.Shots.Single().Prompt, [])]
            }
        };
        var project = new SongClipProject
        {
            Id = id, Name = "CLIP-02", Model = input.Model, Settings = input.Settings,
            Song = input.Song, Reference = input.Reference, References = input.References,
            UltraSettings = input.Settings.Deno, LightPro = draft
        };
        draft.MaterialKey = LightProRevisit.MaterialKey(project, true);
        draft.ApprovedVersion = draft.Version;
        draft.Record("scenes.approved", "manual");
        var cut = SongClipMontageProtocol.Hash(draft.Production);
        run.Hash("audio", audioHash);
        run.Hash("reference", imageHash);
        run.Hash("plan", SongClipMontageProtocol.Hash(script.Plan));
        run.Hash("materials", draft.MaterialKey);
        store.Save(project);
        run.Pass("prepare");

        token.ThrowIfCancellationRequested();
        run.Begin("reopen");
        var opened = store.Load(id);
        var current = opened.LightPro!;
        if (current.Step != 12 || current.Automatic || current.Materials.Cards.Count != 1) run.Fail("Materials");
        run.Pass("reopen");

        token.ThrowIfCancellationRequested();
        run.Begin("navigate");
        for (var step = current.Step - 1; step >= 3; step--)
        {
            current.Revoke();
            LightProRevisit.Go(current, step);
            if (current.Step != step) run.Fail("Materials");
        }
        var card = current.Materials.Cards.Single();
        LightProRevisit.Propose(card, ["V2"]);
        if (card.Parts is not ["V1"] || card.SelectedParts is not ["V2"]) run.Fail("Materials");
        LightProRevisit.Cancel(current.Materials, card);
        LightProRevisit.Go(current, 4);
        store.Save(opened);
        run.Pass("navigate");

        token.ThrowIfCancellationRequested();
        run.Begin("validate");
        var saved = store.Load(id);
        var restored = saved.LightPro!;
        if (restored.Step != 4 || restored.Automatic || !LightProRevisit.CanReturnToLaunch(saved)
            || restored.MaterialKey != draft.MaterialKey || LightProRevisit.MaterialKey(saved, true) != draft.MaterialKey
            || restored.ApprovedVersion != draft.Version || restored.MaterialSummary != draft.MaterialSummary
            || !SongClipReferences.Same(saved.References, project.References)
            || SongClipMontageProtocol.Hash(restored.Production) != cut
            || await H3MontageBinding.HashAsync(song, token) != audioHash
            || await H3MontageBinding.HashAsync(image, token) != imageHash) run.Fail("Materials");
        run.Metric("bound_images", restored.Materials.Cards.Single().Files.Length);
        run.Metric("approved_scenes", restored.Production.Scenes.Length);
        run.Pass("validate");
    }
}
