using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using AIHub.Controls;
using AIHub.Services.SongClip;

namespace AIHub.Tests;

public sealed partial class SongClipMontageUiTests
{
    private static async Task<SongClipScreenwriter> ReviewedScript(SongClipStore store)
    {
        var seed = await ReferenceScript(store);
        var attempt = seed.Attempt with
        {
            NewDirection = true,
            References = seed.Attempt.References!.Select(r =>
                SongClipDirectionReference.Create(r.File, r.Description, new() { Category = r.Kind })).ToArray()
        };
        var analysis = seed.State!.Analysis;
        var plan = seed.State.Selected!.BasePlan!;
        var source = await SongClipDirectionStory.InputKeyAsync(attempt, store, default);
        const string story = "The singer walks through a forest, stops to listen and turns.";
        var direction = new SongClipDirectionProduction(
            new(source, story, story, SongClipFilmier.Model, true, DateTimeOffset.UtcNow, "test"),
            new(analysis, SongClipFilmier.Model, [new(0, 1, new("carry", "present", "live action", 4, story))]));
        const string key = "SongClip.Screenwriter.ScoreReview";
        var second = plan.Shots[1];
        var third = plan.Shots[2];
        var fourth = plan.Shots[3];
        var earlier = second with { Prompt = "The singer walks into the forest meadow." };
        var version = new SongClipScriptVersion { Model = "executor", Complete = true };
        var reviewed = plan with
        {
            InputHash = SongClipMontageProtocol.InputHash(attempt, analysis),
            ScoreChanges = [
                new(2, key, earlier with { Prompt = "The singer runs into the forest meadow." }, earlier, "walks", "move"),
                new(3, key, third with { ReferenceIndices = [2], PerformerVisible = false }, third, "singer", "move"),
                new(2, key, earlier, second, "clearing", "place"),
                new(4, key, fourth, fourth, "turns", "question")]
        };
        version.AcceptPrefix(reviewed);
        version.AcceptPrefix(reviewed);
        Assert.HasCount(4, version.ScoreChanges);
        Assert.IsNull(version.BasePlan!.ScoreChanges);
        var binding = await SongClipScreenwriter.SourceBindingAsync(attempt, store, analysis, default);
        SongClipStore.Atomic(store.Resolve(attempt.ProjectId, "screenwriter/script.json"), new SongClipScreenwriterState
        {
            Analysis = analysis, Versions = [version], SourceBinding = binding,
            BindingSettings = attempt.Settings, Direction = direction
        });
        var script = new SongClipScreenwriter(attempt, store);
        await script.TryLoadAsync(default);
        return script;
    }

    [TestMethod]
    public async Task ScoreUndoRestoresWholeCausePreservesOtherCorrectionsAndSurvivesReopening()
    {
        using var fixture = new Fixture("en");
        var editor = await ReviewedScript(fixture.Store);
        var original = editor.State!.Selected!;
        var first = original.CurrentShot(1);
        editor.SaveRevisions(original, [(2, new("The singer walks into the forest clearing at dawn.", null)
            { RussianText = "Певец выходит на поляну на рассвете." })]);
        original.Scenes[1].TurboOverride = false;
        var restored = editor.UndoScoreGroup(original, "move");
        Assert.AreSame(original, editor.State.Versions[0]);
        Assert.AreSame(restored, editor.State.Selected);
        Assert.AreEqual(first, restored.CurrentShot(1));
        Assert.AreEqual("The singer runs into the forest clearing at dawn.", restored.CurrentShot(2).Prompt);
        Assert.IsNull(restored.Scenes[1].Current.RussianText);
        Assert.IsFalse(restored.Scenes[1].TurboOverride!.Value);
        Assert.IsTrue(original.CurrentShot(3).PerformerVisible);
        Assert.IsFalse(restored.CurrentShot(3).PerformerVisible);
        CollectionAssert.AreEqual(new[] { 2 }, restored.CurrentShot(3).ReferenceIndices);
        Assert.HasCount(2, restored.ScoreChanges);
        Assert.HasCount(4, original.ScoreChanges);
        var reopened = new SongClipScreenwriter(editor.Attempt, fixture.Store);
        await reopened.TryLoadAsync(default);
        var selected = reopened.State!.Selected!;
        Assert.AreEqual(restored.Id, selected.Id);
        Assert.AreEqual("fresh", reopened.Approve(selected).ApprovedScript!.Plan.Shots[2].Transition);
        var last = reopened.UndoScoreGroup(selected, "place");
        Assert.AreEqual("The singer runs into the forest meadow at dawn.", last.CurrentShot(2).Prompt);
        CollectionAssert.AreEqual(new[] { 2 }, last.CurrentShot(3).ReferenceIndices);
        Assert.ThrowsExactly<InvalidOperationException>(() => reopened.UndoScoreGroup(last, "question"));
        Assert.AreEqual("question", last.ScoreChanges.Single().Group);
    }

    [TestMethod]
    public async Task ScoreUndoNeverOverwritesManualEditsOrAppliesHalfAGroup()
    {
        using var fixture = new Fixture("en");
        var editor = await ReviewedScript(fixture.Store);
        var version = editor.State!.Selected!;
        var previous = version.CurrentShot(2);
        Assert.IsTrue(editor.SaveSceneReferences(version, 3, [2], false));
        Assert.ThrowsExactly<InvalidOperationException>(() => editor.UndoScoreGroup(version, "move"));
        Assert.AreEqual(previous, version.CurrentShot(2));
        Assert.IsTrue(editor.SaveSceneReferences(version, 3, [1], true));
        const string draft = "The singer skips into the forest clearing.";
        editor.SaveRevisions(version, [(2, new(draft, null))]);
        Assert.ThrowsExactly<InvalidOperationException>(() => editor.UndoScoreGroup(version, "move"));
        Assert.IsTrue(version.CurrentShot(3).PerformerVisible);
        Assert.AreEqual(draft, version.CurrentShot(2).Prompt);
        Assert.HasCount(1, editor.State.Versions);
        var reopened = new SongClipScreenwriter(editor.Attempt, fixture.Store);
        await reopened.TryLoadAsync(default);
        Assert.AreEqual(draft, reopened.State!.Selected!.CurrentShot(2).Prompt);
        Assert.HasCount(4, reopened.State.Selected.ScoreChanges);
    }

    [TestMethod]
    public void ScoreDeletionKeepsTheGapAndRejectsAnAmbiguousUndo()
    {
        var shot = new SongClipMontageShot(1, 0, 5, "A green lantern glows beside the path.",
            [], "fresh", false, [], "wide", "eye_level");
        var result = shot with { Prompt = "A lantern glows beside the path." };
        var change = new SongClipScoreChange(1, "reason", shot, result, "green", "colour");
        Assert.AreEqual(2, change.Fragment().Start);
        Assert.AreEqual("", change.Fragment().After);
        Assert.AreEqual(shot, change.Restore(result));
        Assert.IsNull(change.Restore(result with { Prompt = "A red lantern glows beside the path." }));
    }

    [TestMethod]
    [DataRow("ru")]
    [DataRow("en")]
    public Task ScoreMarkersProvideKeyboardAccessToGroupedChangesAndWarnings(string language) => OnUi(async () =>
    {
        using var fixture = new Fixture(language);
        var script = await ReviewedScript(fixture.Store);
        var version = script.State!.Selected!;
        if (language == "ru") version.Scenes[1].PendingRussian = "Певец выходит на поляну.";
        var editor = new SongClipScreenwriterControl(script, "executor", fixture.Localize.T,
            _ => Task.FromResult(false), _ => Task.CompletedTask, () => language == "ru");
        var host = Host(editor, language == "ru", 1080, 800);
        try
        {
            host.Show();
            Flush(host);
            var fixedMark = Find<Button>(editor, "Screenwriter.Score.2.1");
            var issue = Find<Button>(editor, "Screenwriter.Score.4.1");
            Assert.IsTrue(fixedMark.IsTabStop && fixedMark.IsEnabled);
            Assert.Contains(fixture.Localize.T("SongClip.Screenwriter.ScoreFixed"), AutomationProperties.GetName(fixedMark));
            Assert.Contains(fixture.Localize.T("SongClip.Screenwriter.ScoreAttention"), AutomationProperties.GetName(issue));
            Assert.IsTrue(Find<TextBlock>(editor, "Screenwriter.References.3").TextDecorations.Count > 0);
            var dialog = editor.ScoreDialog(version, version.ScoreChanges.First());
            try
            {
                dialog.Owner = host;
                dialog.Show();
                Flush(dialog);
                var undo = Find<Button>(dialog, "Screenwriter.Score.Undo");
                Assert.AreEqual(language == "en", undo.IsEnabled);
                Assert.Contains("2, 3", AutomationProperties.GetName(undo));
            }
            finally { dialog.Close(); }
        }
        finally { host.Close(); }
    });
}
