using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class LightProWizardTests
{
    private static LightProduction ReviewCut() => new()
    {
        Script = new(new(), new(), "binding", []),
        Scenes = [new(1, 0, .3, "", "", "", "Sing", "Bow", "wide", "Stage", []),
            new(2, .3, .7, "", "", "", "Walk", "Stop", "medium", "Street", []),
            new(3, .7, 1, "", "", "", "Listen", "Smile", "close", "Park", [])],
        Issues = [new(2, 1, "Stage to street", "Show door"), new(2, 1, "Camera jump", "Pan slowly", Scope: "camera")]
    };

    [TestMethod]
    public void RecheckRetainsOnlyTheAcceptedConflictOnTheSamePair()
    {
        var draft = new LightProDraft { Production = ReviewCut() };
        var state = draft.Production;
        var director = new LightDirector(null!, null!, new(), draft, null!, () => { }, (_, _) => { }, key => key);
        director.AcceptIssue(2, state.Issues[0]);
        var saved = JsonSerializer.Deserialize<LightProDraft>(JsonSerializer.Serialize(draft))!;
        state = saved.Production;
        var entry = saved.History.Single();
        Assert.AreEqual("scene.exception", entry.Kind);
        var audit = JsonSerializer.Deserialize<JsonElement>(entry.Text);
        Assert.IsTrue(audit.GetProperty("Accepted").GetBoolean());
        Assert.AreEqual(SongClipMontageProtocol.Hash(state.Scenes[0]), audit.GetProperty("EarlierHash").GetString());
        var checkedAgain = new[] { state.Issues[0] with { Problem = "Stage to STREET!", Accepted = false }, state.Issues[1] };
        var other = state.Scenes.ToArray();
        other[2] = other[2] with { Prompt = "Store" };
        var retained = LightDirector.MergeReviewIssues(state, other, checkedAgain);
        Assert.HasCount(2, retained);
        Assert.IsTrue(retained[0].Accepted);
        Assert.IsFalse(retained[1].Accepted);
        foreach (var target in new[] { 0, 1 })
        {
            var changed = state.Scenes.ToArray();
            changed[target] = changed[target] with { Prompt = "Another view" };
            // A legacy inspection containing a cached accepted repair cannot waive a new warning.
            var fresh = LightDirector.MergeReviewIssues(state, changed, state.Issues);
            Assert.HasCount(2, fresh);
            Assert.IsFalse(fresh.Any(x => x.Accepted));
        }
        var opening = state.Issues[0] with { Scope = "opening", Repair = new("opening", 2, "street", "a") };
        state.Issues = [opening];
        var paraphrase = opening with { Accepted = false, Problem = "Location changed", Proposal = "Keep the same place" };
        var unrelated = paraphrase with { Repair = new("opening", 3, "street", "b") };
        var result = LightDirector.MergeReviewIssues(state, state.Scenes, [paraphrase, unrelated]);
        Assert.HasCount(2, result);
        Assert.AreEqual(unrelated, result.Single(x => !x.Accepted));
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    [DataRow("ru")]
    [DataRow("en")]
    public async Task RevisitAfterCancelKeepsTheCutAndReusesMaterialsWithoutStartingAModel(string language)
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var labels = new LocalizationService();
        labels.Load(language);
        var view = new SongClipControl(labels.T, store);
        Theme(view, true);
        view.OpenLightPro();
        var type = typeof(SongClipControl);
        object? Call(string name, params object?[] args) => type.GetMethod(name, Flags)!.Invoke(view, args);
        void Click(string key) => Find<Button>(view, "SongClip.LightPro." + key).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var project = (SongClipProject)type.GetField("_project", Flags)!.GetValue(view)!;
        await ImportDetailSongAsync(files.File("audio.wav"), store, project);
        project.References = [];
        project.Name = "Stage";
        var draft = project.LightPro!;
        draft.Materials.Duration = 1;
        draft.Materials.Parts.Add(new() { Id = "V1", Name = "Lead" });
        draft.Materials.Cards.Add(new() { Name = "Singer", Parts = ["V1"] });
        draft.MaterialSummary = "Stage performance";
        draft.SongHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(store.Resolve(project.Id, project.Song), default);
        draft.MaterialKey = (string)Call("LightMaterialKey")!;
        draft.Story = draft.Intent = "The singer leaves the stage.";
        draft.StoryChecked = true;
        draft.ApprovedVersion = draft.Version;
        draft.DetailCheck = new(10, "completed", []);
        draft.Step = 12;
        draft.Production = ReviewCut();
        draft.Production.Issues = [draft.Production.Issues[0] with { Accepted = true }];
        draft.InputSnapshot = (SongClipAttempt)Call("LightAttempt")!;
        draft.Record("verified", draft.InputSnapshot.Id);
        var cut = SongClipMontageProtocol.Hash(draft.Production);
        store.Save(project);
        for (var pass = 0; pass < 2; pass++)
        {
            project = store.Load(project.Id);
            draft = project.LightPro!;
            Call("LightOpen", project);
            Click("Materials");
            Assert.AreEqual(4, draft.Step);
            Click("Back");
            Assert.AreEqual(3, draft.Step);
            Click("Materials.ChangeLink");
            var choice = ScenarioNavigationTests.LogicalDescendants(view).OfType<CheckBox>()
                .Single(x => AutomationProperties.GetName(x).StartsWith("V1 ", StringComparison.Ordinal));
            choice.IsChecked = false;
            choice.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            Assert.IsNotNull(draft.Materials.Cards[0].ProposedParts);
            Click("Back");
            Assert.IsNull(draft.Materials.Cards[0].ProposedParts);
            CollectionAssert.AreEqual(new[] { "V1" }, draft.Materials.Cards[0].Parts);
            Assert.AreEqual(1, draft.Version);
            Assert.AreEqual(1, draft.ApprovedVersion);
            await (Task)Call("LightNextAsync")!;
            Assert.AreEqual(4, draft.Step);
            Assert.IsTrue(await (Task<bool>)Call("LightReuseMaterialsAsync", CancellationToken.None)!);
            if (pass == 0)
            {
                await (Task)Call("LightNextAsync")!;
                Assert.AreEqual(5, draft.Step);
                Assert.AreEqual("materials.reused", draft.History.Last().Kind);
            }
            Assert.IsNull(type.GetField("_lightStudio", Flags)!.GetValue(view));
            Click("ReturnToLaunch");
            Assert.AreEqual(12, draft.Step);
            Assert.IsFalse((bool)type.GetField("_lightChecked", Flags)!.GetValue(view)!);
            Assert.IsNull(draft.StartedAttempt);
            Assert.AreEqual(cut, SongClipMontageProtocol.Hash(store.Load(project.Id).LightPro!.Production));
        }
        draft.Materials.Cards[0].ProposedParts = [];
        Call("LightGo", 3);
        await (Task)Call("LightNextAsync")!;
        await (Task)Call("LightNextAsync")!;
        Assert.IsEmpty(draft.Materials.Cards[0].Parts);
        Assert.AreEqual(2, draft.Version);
        Assert.AreEqual(0, draft.ApprovedVersion);
        Assert.IsNull(draft.Production.Script);
        Assert.IsTrue(draft.History.Any(x => x.Kind == "scenes.archived"));
        Assert.IsFalse(await (Task<bool>)Call("LightReuseMaterialsAsync", CancellationToken.None)!);
    }

    [STATestMethod(UseSTASynchronizationContext = true)]
    public async Task MatchingMaterialKeyStillChecksForChangedOrMissingPhotos()
    {
        using var files = new VideoPreparationTests.TestFiles();
        var store = new SongClipStore(files.File("projects"));
        var local = new LocalizationService();
        local.Load("ru");
        var view = new SongClipControl(local.T, store);
        Theme(view, true);
        view.OpenLightPro();
        var type = typeof(SongClipControl);
        var project = (SongClipProject)type.GetField("_project", Flags)!.GetValue(view)!;
        await ImportDetailSongAsync(files.File("audio.wav"), store, project);
        var draft = project.LightPro!;
        draft.SongHash = await MusicLyricsTimingMetadata.AudioPayloadHashAsync(store.Resolve(project.Id, project.Song), default);
        draft.MaterialSummary = "View";
        var item = SongClipDirectionReference.Create("stage.png", "Scene", new() { Category = "world" });
        var path = store.Resolve(project.Id, item.File);
        SongClipDirectionUiTests.Picture(path);
        var original = File.ReadAllBytes(path);
        var hash = Convert.ToHexStringLower(SHA256.HashData(original));
        var reading = new SongClipDirectionReading(hash, SongClipDirectionReference.InputKey(item, hash), "Scene", "", "", "",
            SongClipDirectionReference.VisionModel, SongClipDirectionReference.VisionProjector, DateTimeOffset.UtcNow);
        project.References = [item with { Direction = item.Direction! with { Reading = reading } }];
        project.Reference = item.File;
        draft.Materials.Cards.Add(new() { Category = "world", Files = [item.File], Description = "Scene" });
        draft.MaterialKey = (string)type.GetMethod("LightMaterialKey", Flags)!.Invoke(view, null)!;
        Task<bool> Reuse() => (Task<bool>)type.GetMethod("LightReuseMaterialsAsync", Flags)!.Invoke(view, [CancellationToken.None])!;
        Assert.IsTrue(await Reuse());
        File.WriteAllBytes(path, [1, 2, 3]);
        var changed = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Reuse());
        Assert.AreEqual(string.Format(local.T("LightPro.MaterialChanged"), 1, 4), changed.Message);
        File.Delete(path);
        var missing = await Assert.ThrowsExactlyAsync<InvalidDataException>(() => Reuse());
        Assert.AreEqual(changed.Message, missing.Message);
        File.WriteAllBytes(path, original);
        Assert.IsTrue(await Reuse());
        draft.MaterialSummary = "";
        Assert.IsFalse(await Reuse());
    }
}
